using System.Collections.Concurrent;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal sealed class DataSubjectKeys(IDataSubjectKeyReader reader, IDataSubjectKeyStore? store, TimeProvider time)
{
    private const int SweepThreshold = 4096;

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, CachedKey> _cache = new(StringComparer.Ordinal);

    public bool OwnsKeys => store is not null;

    public byte[] ForWriting(string subjectId)
    {
        if (TryGetCached(subjectId, out var cached) && cached is not null)
        {
            return cached;
        }

        var key = store is not null
            ? store.GetOrCreateKey(subjectId)
            : reader.FindKey(subjectId) ?? throw new InvalidOperationException(
                "A data subject has no key, and this host reads keys without creating them — it either does " +
                "not own them or runs as a maintenance job. Personal " +
                "data of a subject can only be written once the service that owns the subject has created its key, " +
                "and never after it was erased.");

        Remember(subjectId, EnsureValid(key));
        return key;
    }

    public byte[]? ForReading(string subjectId)
    {
        if (TryGetCached(subjectId, out var cached))
        {
            return cached;
        }

        var key = reader.FindKey(subjectId);
        Remember(subjectId, key is null ? null : EnsureValid(key));
        return key;
    }

    public void Evict(string subjectId) => _cache.TryRemove(subjectId, out _);

    private static byte[] EnsureValid(byte[] key) =>
        key.Length == PersonalDataCipher.KeySize
            ? key
            : throw new InvalidOperationException(
                $"The key store returned a data-subject key of {key.Length} bytes. Personal data " +
                $"is encrypted with AES-256, which needs {PersonalDataCipher.KeySize} bytes.");

    private bool TryGetCached(string subjectId, out byte[]? key)
    {
        if (_cache.TryGetValue(subjectId, out var entry) && entry.ExpiresAt > time.GetUtcNow())
        {
            key = entry.Key;
            return true;
        }

        key = null;
        return false;
    }

    private void Remember(string subjectId, byte[]? key)
    {
        var now = time.GetUtcNow();

        if (_cache.Count >= SweepThreshold)
        {
            foreach (var entry in _cache)
            {
                if (entry.Value.ExpiresAt <= now)
                {
                    _cache.TryRemove(entry);
                }
            }
        }

        _cache[subjectId] = new CachedKey(key, now + Lifetime);
    }

    private sealed record CachedKey(byte[]? Key, DateTimeOffset ExpiresAt);
}
