using GaWeCodes.Thessera.Application.ReadModels;

namespace EventSourced;

/// <summary>
/// Projects a replayed <see cref="Reading"/> into a shadow of <see cref="IReadingReadModelStore"/>
/// and swaps it in once every stream is replayed, so listing keeps answering from the previous rows
/// meanwhile. Discovered and registered automatically because it implements
/// <see cref="IStagedReadModelRebuilder{TAggregate, TKey}"/>;
/// <c>EventSourcedReadModelRebuildRunner.RebuildWithoutDowntimeAsync</c> is what drives it.
/// </summary>
public sealed class ReadingReadModelRebuilder(IReadingReadModelStore store) : IStagedReadModelRebuilder<Reading, ReadingId>
{
    public Task BeginAsync(CancellationToken cancellationToken)
    {
        store.BeginShadow();
        return Task.CompletedTask;
    }

    public Task RebuildAsync(Reading aggregate, CancellationToken cancellationToken)
    {
        store.UpsertShadow(ReadingSnapshot.From(aggregate));
        return Task.CompletedTask;
    }

    public Task SwapAsync(CancellationToken cancellationToken)
    {
        store.SwapShadow();
        return Task.CompletedTask;
    }

    public Task AbortAsync(CancellationToken cancellationToken)
    {
        store.DropShadow();
        return Task.CompletedTask;
    }
}
