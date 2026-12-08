using System.Security.Cryptography;
using GaWeCodes.Thessera.Gdpr.Encryption;
using Microsoft.Extensions.Hosting;

namespace GaWeCodes.Thessera.Gdpr;

/// <summary>
/// A master key held in configuration, for development only. It has a single version and cannot be
/// rotated; outside the <c>Development</c> environment it refuses to be created.
/// </summary>
public sealed class DevelopmentMasterKey : IMasterKey
{
    private const int Version = 1;
    private const string Prefix = "dev:v1:";

    private readonly byte[] _key;

    /// <summary>
    /// Creates the master key.
    /// </summary>
    /// <param name="key">32 random bytes, Base64-encoded.</param>
    /// <param name="environment">The host's environment; it has to be <c>Development</c>.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not 32 Base64-encoded bytes.</exception>
    /// <exception cref="InvalidOperationException">The environment is not <c>Development</c>.</exception>
    public DevelopmentMasterKey(string key, IHostEnvironment environment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(environment);

        if (!environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"A master key from configuration is for development only, and this host runs in " +
                $"'{environment.EnvironmentName}'. Keep the master key in a KMS that can rotate it, such as " +
                "OpenBao Transit through GaWeCodes.Thessera.Gdpr.OpenBao.");
        }

        _key = Parse(key);
    }

    /// <inheritdoc/>
    public WrappedDataSubjectKey CreateKey(string subjectId, Span<byte> key)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        if (key.Length != PersonalDataCipher.KeySize)
        {
            throw new ArgumentException($"A data-subject key has {PersonalDataCipher.KeySize} bytes.", nameof(key));
        }

        RandomNumberGenerator.Fill(key);
        return Wrap(subjectId, key);
    }

    /// <inheritdoc/>
    public byte[] Unwrap(string subjectId, WrappedDataSubjectKey wrapped)
    {
        ArgumentException.ThrowIfNullOrEmpty(subjectId);
        ArgumentNullException.ThrowIfNull(wrapped);

        if (wrapped.MasterKeyVersion != Version || !wrapped.Ciphertext.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw Unreadable(subjectId);
        }

        byte[] sealedKey;

        try
        {
            sealedKey = Convert.FromBase64String(wrapped.Ciphertext[Prefix.Length..]);
        }
        catch (FormatException exception)
        {
            throw new CryptographicException(Unreadable(subjectId).Message, exception);
        }

        return sealedKey.Length <= PersonalDataCipher.NonceSize
            ? throw Unreadable(subjectId)
            : PersonalDataCipher.Decrypt(
                _key,
                subjectId,
                sealedKey.AsSpan(0, PersonalDataCipher.NonceSize),
                sealedKey.AsSpan(PersonalDataCipher.NonceSize));
    }

    /// <inheritdoc/>
    public ValueTask<byte[]> UnwrapAsync(string subjectId, WrappedDataSubjectKey wrapped, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Unwrap(subjectId, wrapped));

    /// <inheritdoc/>
    public Task<WrappedDataSubjectKey> RewrapAsync(string subjectId, WrappedDataSubjectKey wrapped, CancellationToken cancellationToken)
    {
        var key = Unwrap(subjectId, wrapped);

        try
        {
            return Task.FromResult(Wrap(subjectId, key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <inheritdoc/>
    public Task<MasterKeyVersions> GetVersionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new MasterKeyVersions(Version, Version));

    private static byte[] Parse(string key)
    {
        byte[] bytes;

        try
        {
            bytes = Convert.FromBase64String(key);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException(
                "The master key is not Base64. Supply 32 random bytes, Base64-encoded.",
                nameof(key),
                exception);
        }

        return bytes.Length == PersonalDataCipher.KeySize
            ? bytes
            : throw new ArgumentException(
                $"The master key has {bytes.Length} bytes. It wraps every data-subject key with AES-256, which needs " +
                $"{PersonalDataCipher.KeySize}; supply 32 random bytes, Base64-encoded.",
                nameof(key));
    }

    private static CryptographicException Unreadable(string subjectId) =>
        new($"The stored key of the data subject '{subjectId}' was not wrapped by a development master key.");

    private WrappedDataSubjectKey Wrap(string subjectId, ReadOnlySpan<byte> key)
    {
        var (nonce, sealedText) = PersonalDataCipher.Encrypt(_key, subjectId, key);
        return new WrappedDataSubjectKey(Prefix + Convert.ToBase64String([.. nonce, .. sealedText]), Version);
    }
}
