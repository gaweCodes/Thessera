using GaWeCodes.Thessera.Application.DomainEvents;

namespace Erasure;

/// <summary>
/// Keeps <see cref="IReadingReadModelStore"/> current. An event the stored
/// <see cref="ReadingView.Version"/> already reflects is skipped, so a retried projection - or one
/// parked during a rebuild that already holds it - changes nothing.
/// </summary>
public sealed class ReadingProjection(IReadingReadModelStore store)
    : IProjectionHandler<ReadingRecorded>,
      IProjectionHandler<ReadingErased>
{
    public Task HandleAsync(ReadingRecorded domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        ArgumentNullException.ThrowIfNull(metadata);

        if (store.Find(domainEvent.ReadingId.Value) is not { } stored || stored.Version < metadata.Version)
        {
            store.Upsert(new ReadingView(domainEvent.ReadingId.Value, domainEvent.PatientId.Value, domainEvent.Value, domainEvent.OccurredAt, metadata.Version));
        }

        return Task.CompletedTask;
    }

    public Task HandleAsync(ReadingErased domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        store.Remove(domainEvent.ReadingId.Value);
        return Task.CompletedTask;
    }
}
