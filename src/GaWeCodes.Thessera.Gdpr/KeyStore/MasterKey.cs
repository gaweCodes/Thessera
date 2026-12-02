using System.Security.Cryptography;
using GaWeCodes.Thessera.Gdpr.Encryption;

namespace GaWeCodes.Thessera.Gdpr.KeyStore;

internal sealed class MasterKey
{
    private const byte WrapVersion = 1;
    private const int HeaderSize = 1 + PersonalDataCipher.NonceSize;

    private readonly byte[] _key;

    private MasterKey(byte[] key) => _key = key;

    public static MasterKey Parse(string base64, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base64, parameterName);

        byte[] key;

        try
        {
            key = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException(
                "The master key is not Base64. Supply 32 random bytes, Base64-encoded, from a secret store.",
                parameterName,
                exception);
        }

        return key.Length == PersonalDataCipher.KeySize
            ? new MasterKey(key)
            : throw new ArgumentException(
                $"The master key has {key.Length} bytes. It wraps every data-subject key with AES-256, which needs " +
                $"{PersonalDataCipher.KeySize}; supply 32 random bytes, Base64-encoded.",
                parameterName);
    }

    public byte[] Wrap(string subjectId, byte[] dataKey)
    {
        var (nonce, sealedText) = PersonalDataCipher.Encrypt(_key, subjectId, dataKey);
        var wrapped = new byte[HeaderSize + sealedText.Length];

        wrapped[0] = WrapVersion;
        nonce.CopyTo(wrapped, 1);
        sealedText.CopyTo(wrapped, HeaderSize);

        return wrapped;
    }

    public byte[] Unwrap(string subjectId, byte[] wrapped)
    {
        return wrapped.Length <= HeaderSize || wrapped[0] != WrapVersion
            ? throw new CryptographicException(
                $"The stored key of the data subject '{subjectId}' has a wrapping this version cannot read.")
            : PersonalDataCipher.Decrypt(
                _key,
                subjectId,
                wrapped.AsSpan(1, PersonalDataCipher.NonceSize),
                wrapped.AsSpan(HeaderSize));
    }
}
