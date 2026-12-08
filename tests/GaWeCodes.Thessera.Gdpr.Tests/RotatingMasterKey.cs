using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GaWeCodes.Thessera.Gdpr;

namespace GaWeCodes.Thessera.Tests;

internal sealed class RotatingMasterKey : IMasterKey
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly List<byte[]> _versions = [];

    public RotatingMasterKey() => Rotate();

    public int Latest => _versions.Count;

    public int OldestDecryptable { get; set; } = 1;

    public void Rotate() => _versions.Add(RandomNumberGenerator.GetBytes(32));

    public WrappedDataSubjectKey CreateKey(string subjectId, Span<byte> key)
    {
        RandomNumberGenerator.Fill(key);
        return Wrap(subjectId, key);
    }

    public byte[] Unwrap(string subjectId, WrappedDataSubjectKey wrapped)
    {
        var version = wrapped.MasterKeyVersion;
        var prefix = Prefix(version);

        if (version < OldestDecryptable || version > Latest || !wrapped.Ciphertext.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new CryptographicException($"Version {version} cannot be decrypted.");
        }

        var sealedKey = Convert.FromBase64String(wrapped.Ciphertext[prefix.Length..]);
        var key = new byte[sealedKey.Length - NonceSize - TagSize];
        using var aes = new AesGcm(_versions[version - 1], TagSize);
        aes.Decrypt(
            sealedKey.AsSpan(0, NonceSize),
            sealedKey.AsSpan(NonceSize, key.Length),
            sealedKey.AsSpan(NonceSize + key.Length),
            key,
            Encoding.UTF8.GetBytes(subjectId));
        return key;
    }

    public ValueTask<byte[]> UnwrapAsync(string subjectId, WrappedDataSubjectKey wrapped, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Unwrap(subjectId, wrapped));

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

    public Task<MasterKeyVersions> GetVersionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new MasterKeyVersions(Latest, OldestDecryptable));

    private static string Prefix(int version) => string.Create(CultureInfo.InvariantCulture, $"v{version}|");

    private WrappedDataSubjectKey Wrap(string subjectId, ReadOnlySpan<byte> key)
    {
        var sealedKey = new byte[NonceSize + key.Length + TagSize];
        RandomNumberGenerator.Fill(sealedKey.AsSpan(0, NonceSize));
        using var aes = new AesGcm(_versions[Latest - 1], TagSize);
        aes.Encrypt(
            sealedKey.AsSpan(0, NonceSize),
            key,
            sealedKey.AsSpan(NonceSize, key.Length),
            sealedKey.AsSpan(NonceSize + key.Length),
            Encoding.UTF8.GetBytes(subjectId));
        return new WrappedDataSubjectKey(Prefix(Latest) + Convert.ToBase64String(sealedKey), Latest);
    }
}
