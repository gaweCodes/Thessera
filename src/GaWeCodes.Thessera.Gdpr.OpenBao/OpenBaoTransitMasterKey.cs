using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GaWeCodes.Thessera.Gdpr.OpenBao;

/// <summary>
/// A master key held in OpenBao Transit. Data-subject keys are generated, unwrapped and re-wrapped there, bound
/// to their subject through a derived key context; the master key itself never reaches this process.
/// </summary>
public sealed class OpenBaoTransitMasterKey : IMasterKey, IDisposable
{
    private const string CiphertextPrefix = "vault:v";
    private const int DataSubjectKeySize = 32;

    private readonly Connection _connection;
    private readonly SocketsHttpHandler? _ownHandler;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _login = new(1, 1);
    private readonly TimeProvider _time;
    private Session? _session;

    /// <summary>
    /// Creates the master key with its own HTTP client, whose requests time out after ten seconds. Nothing is sent
    /// to OpenBao until it is first used.
    /// </summary>
    /// <param name="options">Where the key lives and how to log in.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An option is empty, or the address is not HTTPS and not on a loopback address.</exception>
    public OpenBaoTransitMasterKey(OpenBaoTransitOptions options)
        : this(Connection.Of(options), httpClient: null, TimeProvider.System)
    {
    }

    /// <summary>
    /// Creates the master key on an HTTP client the caller owns, so its handler, timeout and lifetime are the
    /// caller's to configure. The client is not disposed with the master key.
    /// </summary>
    /// <param name="options">Where the key lives and how to log in.</param>
    /// <param name="httpClient">The client every request to OpenBao is sent with.</param>
    /// <param name="timeProvider">The clock the login session is renewed by.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An option is empty, or the address is not HTTPS and not on a loopback address.</exception>
    public OpenBaoTransitMasterKey(OpenBaoTransitOptions options, HttpClient httpClient, TimeProvider timeProvider)
        : this(
            Connection.Of(options),
            httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
            timeProvider ?? throw new ArgumentNullException(nameof(timeProvider)))
    {
    }

    private OpenBaoTransitMasterKey(Connection connection, HttpClient? httpClient, TimeProvider timeProvider)
    {
        _connection = connection;
        _time = timeProvider;

        if (httpClient is null)
        {
            _ownHandler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
            _http = new HttpClient(_ownHandler) { Timeout = TimeSpan.FromSeconds(10) };
        }
        else
        {
            _http = httpClient;
        }
    }

    private enum Failure
    {
        Fault,
        Cryptographic,
    }

    /// <inheritdoc/>
    public WrappedDataSubjectKey CreateKey(string subjectId, Span<byte> key)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        if (key.Length != DataSubjectKeySize)
        {
            throw new ArgumentException($"A data-subject key has {DataSubjectKeySize} bytes.", nameof(key));
        }

        using var response = Send(_connection.DataKey, Body(("context", Context(subjectId))), Failure.Fault);
        var data = Data(response);
        var ciphertext = RequiredString(data, "ciphertext");

        if (!Convert.TryFromBase64String(RequiredString(data, "plaintext"), key, out var written) || written != DataSubjectKeySize)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidOperationException($"OpenBao returned a data key that is not {DataSubjectKeySize} bytes.");
        }

        return new WrappedDataSubjectKey(ciphertext, VersionOf(ciphertext));
    }

    /// <inheritdoc/>
    public byte[] Unwrap(string subjectId, WrappedDataSubjectKey wrapped)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);
        ArgumentNullException.ThrowIfNull(wrapped);
        EnsureConsistent(wrapped);

        using var response = Send(_connection.Decrypt, Unwrapping(subjectId, wrapped), Failure.Cryptographic);
        return Plaintext(response);
    }

    /// <inheritdoc/>
    public async ValueTask<byte[]> UnwrapAsync(string subjectId, WrappedDataSubjectKey wrapped, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);
        ArgumentNullException.ThrowIfNull(wrapped);
        EnsureConsistent(wrapped);

        using var response = await SendAsync(_connection.Decrypt, Unwrapping(subjectId, wrapped), Failure.Cryptographic, cancellationToken)
            .ConfigureAwait(false);
        return Plaintext(response);
    }

    /// <inheritdoc/>
    public async Task<WrappedDataSubjectKey> RewrapAsync(
        string subjectId,
        WrappedDataSubjectKey wrapped,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);
        ArgumentNullException.ThrowIfNull(wrapped);
        EnsureConsistent(wrapped);

        using var response = await SendAsync(_connection.Rewrap, Unwrapping(subjectId, wrapped), Failure.Cryptographic, cancellationToken)
            .ConfigureAwait(false);
        var ciphertext = RequiredString(Data(response), "ciphertext");

        return new WrappedDataSubjectKey(ciphertext, VersionOf(ciphertext));
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">
    /// The Transit key is not a derived, non-exportable, non-deletable AES-256-GCM key without plaintext backup.
    /// </exception>
    public async Task<MasterKeyVersions> GetVersionsAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(_connection.Key, body: null, Failure.Fault, cancellationToken).ConfigureAwait(false);
        var data = Data(response);
        var violations = new List<string>();

        Expect(data, "type", "aes256-gcm96", violations);
        Expect(data, "derived", expected: true, violations);
        Expect(data, "convergent_encryption", expected: false, violations);
        Expect(data, "exportable", expected: false, violations);
        Expect(data, "allow_plaintext_backup", expected: false, violations);
        Expect(data, "deletion_allowed", expected: false, violations);

        return violations.Count > 0
            ? throw new InvalidOperationException(
                "The OpenBao Transit key is not hardened enough to be the master key: " + string.Join("; ", violations) +
                ". Create it with type aes256-gcm96 and derived=true, and leave it non-exportable, without plaintext " +
                "backup and protected from deletion.")
            : new MasterKeyVersions(RequiredInt(data, "latest_version"), RequiredInt(data, "min_decryption_version"));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_connection.Credentials);
        _login.Dispose();

        if (_ownHandler is not null)
        {
            _http.Dispose();
            _ownHandler.Dispose();
        }
    }

    private static string Path(string mount) =>
        string.Join('/', mount.Trim('/').Split('/').Select(Uri.EscapeDataString));

    private static string Context(string subjectId) => Convert.ToBase64String(Encoding.UTF8.GetBytes(subjectId));

    private static byte[] Unwrapping(string subjectId, WrappedDataSubjectKey wrapped) =>
        Body(("ciphertext", wrapped.Ciphertext), ("context", Context(subjectId)));

    private static byte[] Body(params ReadOnlySpan<(string Name, string Value)> properties)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            foreach (var (name, value) in properties)
            {
                writer.WriteString(name, value);
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static int VersionOf(string ciphertext)
    {
        var end = ciphertext.IndexOf(':', CiphertextPrefix.Length);

        return ciphertext.StartsWith(CiphertextPrefix, StringComparison.Ordinal)
            && end > CiphertextPrefix.Length
            && int.TryParse(
                ciphertext.AsSpan(CiphertextPrefix.Length, end - CiphertextPrefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var version)
                ? version
                : throw new CryptographicException("The wrapped data-subject key is not an OpenBao Transit ciphertext.");
    }

    private static void EnsureConsistent(WrappedDataSubjectKey wrapped)
    {
        if (VersionOf(wrapped.Ciphertext) != wrapped.MasterKeyVersion)
        {
            throw new CryptographicException(
                $"The stored key of the data subject claims master key version {wrapped.MasterKeyVersion}, " +
                "but its ciphertext was wrapped under another one.");
        }
    }

    private static byte[] Plaintext(JsonDocument response)
    {
        var key = Convert.FromBase64String(RequiredString(Data(response), "plaintext"));

        if (key.Length != DataSubjectKeySize)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new CryptographicException("The stored key of the data subject is not a data-subject key.");
        }

        return key;
    }

    private static JsonElement Data(JsonDocument response) =>
        response.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            ? data
            : throw Unexpected("data");

    private static string RequiredString(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw Unexpected(name);

    private static int RequiredInt(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : throw Unexpected(name);

    private static InvalidOperationException Unexpected(string name) =>
        new($"OpenBao answered without the expected '{name}'. Check that the address points to OpenBao and the mounts are right.");

    private static void Expect(JsonElement data, string name, string expected, List<string> violations)
    {
        if (!data.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || value.GetString() != expected)
        {
            violations.Add($"{name} is not {expected}");
        }
    }

    private static void Expect(JsonElement data, string name, bool expected, List<string> violations)
    {
        if (!data.TryGetProperty(name, out var value) || value.ValueKind != (expected ? JsonValueKind.True : JsonValueKind.False))
        {
            violations.Add($"{name} is not {(expected ? "true" : "false")}");
        }
    }

    private static HttpRequestMessage Request(Uri endpoint, byte[]? body, string? token)
    {
        var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, endpoint);

        if (token is not null)
        {
            request.Headers.Add("X-Vault-Token", token);
        }

        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        return request;
    }

    private static JsonDocument? TryParse(Stream stream)
    {
        try
        {
            return JsonDocument.Parse(stream);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<JsonDocument?> TryParseAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Errors(JsonDocument? document) =>
        document is not null
        && document.RootElement.ValueKind == JsonValueKind.Object
        && document.RootElement.TryGetProperty("errors", out var errors)
        && errors.ValueKind == JsonValueKind.Array
            ? string.Join("; ", errors.EnumerateArray().Select(static error => error.ToString()))
            : "no error given";

    private static Exception Refusal(HttpStatusCode status, JsonDocument? document, Uri endpoint, Failure failure)
    {
        using (document)
        {
            var errors = Errors(document);

            return status == HttpStatusCode.BadRequest && failure == Failure.Cryptographic
                ? new CryptographicException(
                    $"OpenBao refused to unwrap a data-subject key: {errors}. It belongs to another data subject, was " +
                    "wrapped under another master key, or its master key version is no longer decryptable.")
                : new InvalidOperationException($"OpenBao answered {(int)status} ({status}) to '{endpoint.AbsolutePath}': {errors}");
        }
    }

    private static InvalidOperationException LoginRefusal(HttpStatusCode status, JsonDocument? document)
    {
        using (document)
        {
            return new InvalidOperationException(
                $"The AppRole login at OpenBao failed with {(int)status} ({status}): {Errors(document)}. Check the role " +
                "ID and secret ID, and whether the secret ID has expired or is bound to other addresses.");
        }
    }

    private Session? Current()
    {
        var session = Volatile.Read(ref _session);
        return session is not null && _time.GetUtcNow() < session.RenewAt ? session : null;
    }

    private void Forget(Session session) => Interlocked.CompareExchange(ref _session, null, session);

    private Session Remember(JsonDocument? document)
    {
        using (document)
        {
            if (document is null
                || !document.RootElement.TryGetProperty("auth", out var auth)
                || auth.ValueKind != JsonValueKind.Object)
            {
                throw Unexpected("auth");
            }

            var lease = RequiredInt(auth, "lease_duration");
            var session = new Session(
                RequiredString(auth, "client_token"),
                lease > 0 ? _time.GetUtcNow().AddSeconds(lease * 2.0 / 3.0) : DateTimeOffset.MaxValue);

            Volatile.Write(ref _session, session);
            return session;
        }
    }

    private JsonDocument Send(Uri endpoint, byte[]? body, Failure failure)
    {
        for (var attempt = 0; ; attempt++)
        {
            var session = LogIn();

            using var request = Request(endpoint, body, session.Token);
            using var response = _http.Send(request);
            using var stream = response.Content.ReadAsStream();

            if (response.IsSuccessStatusCode)
            {
                return TryParse(stream) ?? throw Unexpected("data");
            }

            if (response.StatusCode == HttpStatusCode.Forbidden && attempt == 0)
            {
                Forget(session);
                continue;
            }

            throw Refusal(response.StatusCode, TryParse(stream), endpoint, failure);
        }
    }

    private async Task<JsonDocument> SendAsync(Uri endpoint, byte[]? body, Failure failure, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var session = await LogInAsync(cancellationToken).ConfigureAwait(false);

            using var request = Request(endpoint, body, session.Token);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            await using (stream.ConfigureAwait(false))
            {
                if (response.IsSuccessStatusCode)
                {
                    return await TryParseAsync(stream, cancellationToken).ConfigureAwait(false) ?? throw Unexpected("data");
                }

                if (response.StatusCode == HttpStatusCode.Forbidden && attempt == 0)
                {
                    Forget(session);
                    continue;
                }

                throw Refusal(response.StatusCode, await TryParseAsync(stream, cancellationToken).ConfigureAwait(false), endpoint, failure);
            }
        }
    }

    private Session LogIn()
    {
        if (Current() is { } current)
        {
            return current;
        }

        _login.Wait();

        try
        {
            if (Current() is { } renewed)
            {
                return renewed;
            }

            using var request = Request(_connection.Login, _connection.Credentials, token: null);
            using var response = _http.Send(request);
            using var stream = response.Content.ReadAsStream();

            return response.IsSuccessStatusCode
                ? Remember(TryParse(stream))
                : throw LoginRefusal(response.StatusCode, TryParse(stream));
        }
        finally
        {
            _login.Release();
        }
    }

    private async Task<Session> LogInAsync(CancellationToken cancellationToken)
    {
        if (Current() is { } current)
        {
            return current;
        }

        await _login.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (Current() is { } renewed)
            {
                return renewed;
            }

            using var request = Request(_connection.Login, _connection.Credentials, token: null);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            await using (stream.ConfigureAwait(false))
            {
                return response.IsSuccessStatusCode
                    ? Remember(await TryParseAsync(stream, cancellationToken).ConfigureAwait(false))
                    : throw LoginRefusal(response.StatusCode, await TryParseAsync(stream, cancellationToken).ConfigureAwait(false));
            }
        }
        finally
        {
            _login.Release();
        }
    }

    private sealed record Connection(Uri Login, Uri DataKey, Uri Decrypt, Uri Rewrap, Uri Key, byte[] Credentials)
    {
        public static Connection Of(OpenBaoTransitOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(options.Address, nameof(options));
            ArgumentException.ThrowIfNullOrWhiteSpace(options.KeyName, nameof(options));
            ArgumentException.ThrowIfNullOrWhiteSpace(options.RoleId, nameof(options));
            ArgumentException.ThrowIfNullOrWhiteSpace(options.SecretId, nameof(options));
            ArgumentException.ThrowIfNullOrWhiteSpace(options.TransitMount, nameof(options));
            ArgumentException.ThrowIfNullOrWhiteSpace(options.AppRoleMount, nameof(options));

            var address = options.Address;

            if (!address.IsAbsoluteUri
                || !(address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)))
            {
                throw new ArgumentException(
                    $"The OpenBao address '{address}' is neither HTTPS nor on a loopback address. Data-subject keys " +
                    "travel over this connection in plaintext, so it has to be encrypted.",
                    nameof(options));
            }

            var root = new Uri(address.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/v1/");
            var transit = Path(options.TransitMount);
            var key = Uri.EscapeDataString(options.KeyName);

            return new Connection(
                new Uri(root, $"auth/{Path(options.AppRoleMount)}/login"),
                new Uri(root, $"{transit}/datakey/plaintext/{key}"),
                new Uri(root, $"{transit}/decrypt/{key}"),
                new Uri(root, $"{transit}/rewrap/{key}"),
                new Uri(root, $"{transit}/keys/{key}"),
                Body(("role_id", options.RoleId), ("secret_id", options.SecretId)));
        }
    }

    private sealed record Session(string Token, DateTimeOffset RenewAt);
}
