using System.Collections.Concurrent;
using System.Security.Cryptography;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Gdpr;

namespace GaWeCodes.Thessera.Tests;

public sealed class InMemoryKeyStore : IDataSubjectKeyStore
{
    private readonly ConcurrentDictionary<string, byte[]> _keys = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _tombstones = new();

    public byte[]? FindKey(string subjectId) => _keys.TryGetValue(subjectId, out var key) ? key : null;

    public byte[] GetOrCreateKey(string subjectId) =>
        _tombstones.ContainsKey(subjectId)
            ? throw new DataSubjectErasedException($"The data subject '{subjectId}' was erased.")
            : _keys.GetOrAdd(subjectId, static _ => RandomNumberGenerator.GetBytes(32));

    public Task EraseAsync(string subjectId, DateTimeOffset erasedAt, CancellationToken cancellationToken)
    {
        _keys.TryRemove(subjectId, out _);
        _tombstones.TryAdd(subjectId, erasedAt);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DataSubjectTombstone>> GetTombstonesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DataSubjectTombstone>>(
            [.. _tombstones.Select(static pair => new DataSubjectTombstone(pair.Key, pair.Value))]);

    public Task<int> DeleteTombstonesErasedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var deleted = 0;

        foreach (var pair in _tombstones)
        {
            if (pair.Value < cutoff && _tombstones.TryRemove(pair.Key, out _))
            {
                deleted++;
            }
        }

        return Task.FromResult(deleted);
    }
}
