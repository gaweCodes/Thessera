using GaWeCodes.Thessera.Application.ReadModels;

namespace Erasure;

/// <summary>
/// Replays the Marten streams into a shadow of <see cref="IReadingReadModelStore"/> and swaps it in
/// once every stream is replayed, so listing keeps answering from the previous rows meanwhile. An
/// erased reading's stream is deleted, so a rebuild can never bring it back.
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
        store.UpsertShadow(ReadingView.From(aggregate));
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
