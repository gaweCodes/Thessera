using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using GaWeCodes.Thessera.Application.Privacy;

namespace GaWeCodes.Thessera.Gdpr.Pseudonyms;

internal sealed class HmacPseudonymizer : IPseudonymizer
{
    public const int MinimumSecretSize = 32;

    private const int LengthPrefixSize = sizeof(int);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly (int Version, byte[] Secret)[] _currentFirst;

    private HmacPseudonymizer((int Version, byte[] Secret)[] currentFirst) => _currentFirst = currentFirst;

    public int CurrentSecretVersion => _currentFirst[0].Version;

    public static HmacPseudonymizer Create(int currentSecretVersion, IReadOnlyDictionary<int, string> secrets)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(currentSecretVersion, 1);
        ArgumentNullException.ThrowIfNull(secrets);

        if (!secrets.ContainsKey(currentSecretVersion))
        {
            throw new ArgumentException(
                $"No secret has the current version {currentSecretVersion}. Add it to the secrets, or name a version that is there.",
                nameof(secrets));
        }

        var parsed = new List<(int Version, byte[] Secret)>(secrets.Count);
        foreach (var (version, secret) in secrets)
        {
            if (version < 1)
            {
                throw new ArgumentException($"The secret version {version} is less than 1; number secrets from 1 upward.", nameof(secrets));
            }

            var bytes = Parse(version, secret, nameof(secrets));
            if (parsed.Exists(other => CryptographicOperations.FixedTimeEquals(other.Secret, bytes)))
            {
                throw new ArgumentException(
                    $"The secret of version {version} is also configured under another version. A new version needs a new secret; " +
                    "otherwise re-keying changes nothing but the version.",
                    nameof(secrets));
            }

            parsed.Add((version, bytes));
        }

        return new HmacPseudonymizer([
            .. parsed
                .OrderByDescending(entry => entry.Version == currentSecretVersion)
                .ThenByDescending(entry => entry.Version),
        ]);
    }

    public Pseudonym Compute(string purpose, params ReadOnlySpan<string> parts)
    {
        var message = Encode(purpose, parts);
        return Hash(_currentFirst[0], message);
    }

    public IReadOnlyList<Pseudonym> ComputeUnderEverySecret(string purpose, params ReadOnlySpan<string> parts)
    {
        var message = Encode(purpose, parts);
        var pseudonyms = new Pseudonym[_currentFirst.Length];

        for (var index = 0; index < _currentFirst.Length; index++)
        {
            pseudonyms[index] = Hash(_currentFirst[index], message);
        }

        return pseudonyms;
    }

    private static Pseudonym Hash((int Version, byte[] Secret) secret, byte[] message) =>
        new(secret.Version, Base64Url.EncodeToString(HMACSHA256.HashData(secret.Secret, message)));

    private static byte[] Encode(string purpose, ReadOnlySpan<string> parts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        if (parts.IsEmpty)
        {
            throw new ArgumentException("A pseudonym needs at least one part of the identity.", nameof(parts));
        }

        var size = LengthPrefixSize + StrictUtf8.GetByteCount(purpose);
        foreach (var part in parts)
        {
            if (part is null)
            {
                throw new ArgumentException("A part of the identity is null; pass an empty string for a part that is empty.", nameof(parts));
            }

            size += LengthPrefixSize + StrictUtf8.GetByteCount(part);
        }

        var message = new byte[size];
        var written = Write(purpose, message);
        foreach (var part in parts)
        {
            written += Write(part, message.AsSpan(written));
        }

        return message;
    }

    private static int Write(string text, Span<byte> destination)
    {
        var length = StrictUtf8.GetBytes(text, destination[LengthPrefixSize..]);
        BinaryPrimitives.WriteInt32BigEndian(destination, length);
        return LengthPrefixSize + length;
    }

    private static byte[] Parse(int version, string secret, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new ArgumentException($"The secret of version {version} is blank.", parameterName);
        }

        byte[] bytes;

        try
        {
            bytes = Convert.FromBase64String(secret);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException(
                $"The secret of version {version} is not Base64. Supply at least {MinimumSecretSize} random bytes, " +
                "Base64-encoded, from a secret store.",
                parameterName,
                exception);
        }

        return bytes.Length >= MinimumSecretSize
            ? bytes
            : throw new ArgumentException(
                $"The secret of version {version} has {bytes.Length} bytes. HMAC-SHA256 needs at least {MinimumSecretSize} " +
                "to be as strong as its output; supply that many random bytes, Base64-encoded.",
                parameterName);
    }
}
