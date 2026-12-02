using System.Collections.Concurrent;

namespace ErasureWithMessaging;

/// <summary>
/// An in-memory stand-in for a dedicated read database.
/// </summary>
public sealed class ReadingReadModelStore : IReadingReadModelStore
{
    private readonly ConcurrentDictionary<Guid, ReadingView> _rows = new();

    public void Clear() => _rows.Clear();

    public void Upsert(ReadingView view) => _rows[view.Id] = view;

    public void Remove(Guid id) => _rows.TryRemove(id, out _);

    public IReadOnlyCollection<ReadingView> All() => [.. _rows.Values];
}
