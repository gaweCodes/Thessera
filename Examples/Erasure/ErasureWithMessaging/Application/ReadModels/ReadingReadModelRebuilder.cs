using GaWeCodes.Thessera.Application.ReadModels;

namespace ErasureWithMessaging;

/// <summary>
/// Refills <see cref="IReadingReadModelStore"/> by replaying the Marten streams at startup. An erased
/// reading's stream is deleted, so a rebuild can never bring it back.
/// </summary>
public sealed class ReadingReadModelRebuilder(IReadingReadModelStore store) : IReadModelRebuilder<Reading, ReadingId>
{
    public Task ClearAsync(CancellationToken cancellationToken)
    {
        store.Clear();
        return Task.CompletedTask;
    }

    public Task RebuildAsync(Reading aggregate, CancellationToken cancellationToken)
    {
        store.Upsert(ReadingView.From(aggregate));
        return Task.CompletedTask;
    }
}
