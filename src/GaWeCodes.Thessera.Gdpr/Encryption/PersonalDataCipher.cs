using System.Security.Cryptography;
using System.Text;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal static class PersonalDataCipher
{
    public const int KeySize = 32;

    public const int NonceSize = 12;

    public const int TagSize = 16;

    public static byte[] CreateKey() => RandomNumberGenerator.GetBytes(KeySize);

    public static (byte[] Nonce, byte[] Sealed) Encrypt(byte[] key, string subjectId, ReadOnlySpan<byte> plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var sealedText = new byte[plaintext.Length + TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(
            nonce,
            plaintext,
            sealedText.AsSpan(0, plaintext.Length),
            sealedText.AsSpan(plaintext.Length),
            Encoding.UTF8.GetBytes(subjectId));

        return (nonce, sealedText);
    }

    public static byte[] Decrypt(byte[] key, string subjectId, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> sealedText)
    {
        if (nonce.Length != NonceSize || sealedText.Length < TagSize)
        {
            throw new CryptographicException("The encrypted value is truncated.");
        }

        var plaintext = new byte[sealedText.Length - TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(
            nonce,
            sealedText[..plaintext.Length],
            sealedText[plaintext.Length..],
            plaintext,
            Encoding.UTF8.GetBytes(subjectId));

        return plaintext;
    }
}
