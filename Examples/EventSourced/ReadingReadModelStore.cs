using System.Collections.Concurrent;

namespace EventSourced;

/// <summary>
/// An in-memory stand-in for a dedicated read database. It is deliberately the only thing
/// <see cref="ReadingReadModelRebuilder"/> writes to and <see cref="ListReadingsHandler"/> reads
/// from - the Marten event store underneath is never touched to answer a query.
/// </summary>
public sealed class ReadingReadModelStore : IReadingReadModelStore
{
    private ConcurrentDictionary<int, ReadingSnapshot> _live = new();
    private ConcurrentDictionary<int, ReadingSnapshot>? _shadow;

    public void BeginShadow() => Volatile.Write(ref _shadow, new ConcurrentDictionary<int, ReadingSnapshot>());

    public void UpsertShadow(ReadingSnapshot snapshot) =>
        (Volatile.Read(ref _shadow) ?? throw new InvalidOperationException("No rebuild has begun."))[snapshot.Id] = snapshot;

    public void SwapShadow() =>
        Volatile.Write(ref _live, Interlocked.Exchange(ref _shadow, null) ?? throw new InvalidOperationException("No rebuild has begun."));

    public void DropShadow() => Volatile.Write(ref _shadow, null);

    public IReadOnlyCollection<ReadingSnapshot> All() => [.. Volatile.Read(ref _live).Values];
}
