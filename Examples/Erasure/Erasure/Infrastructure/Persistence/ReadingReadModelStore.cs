using System.Collections.Concurrent;

namespace Erasure;

/// <summary>
/// An in-memory stand-in for a dedicated read database.
/// </summary>
public sealed class ReadingReadModelStore : IReadingReadModelStore
{
    private ConcurrentDictionary<Guid, ReadingView> _live = new();
    private ConcurrentDictionary<Guid, ReadingView>? _shadow;

    public ReadingView? Find(Guid id) => Volatile.Read(ref _live).TryGetValue(id, out var view) ? view : null;

    public void Upsert(ReadingView view) => Volatile.Read(ref _live)[view.Id] = view;

    public void Remove(Guid id) => Volatile.Read(ref _live).TryRemove(id, out _);

    public IReadOnlyCollection<ReadingView> All() => [.. Volatile.Read(ref _live).Values];

    public void BeginShadow() => Volatile.Write(ref _shadow, new ConcurrentDictionary<Guid, ReadingView>());

    public void UpsertShadow(ReadingView view) =>
        (Volatile.Read(ref _shadow) ?? throw new InvalidOperationException("No rebuild has begun."))[view.Id] = view;

    public void SwapShadow() =>
        Volatile.Write(ref _live, Interlocked.Exchange(ref _shadow, null) ?? throw new InvalidOperationException("No rebuild has begun."));

    public void DropShadow() => Volatile.Write(ref _shadow, null);
}
