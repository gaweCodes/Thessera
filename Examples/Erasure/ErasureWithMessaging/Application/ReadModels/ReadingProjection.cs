using GaWeCodes.Thessera.Application.DomainEvents;

namespace ErasureWithMessaging;

/// <summary>
/// Keeps <see cref="IReadingReadModelStore"/> current. Every step is idempotent, because a projection
/// may see the same event again after a retry.
/// </summary>
public sealed class ReadingProjection(IReadingReadModelStore store)
    : IProjectionHandler<ReadingRecorded>,
      IProjectionHandler<ReadingErased>
{
    public Task HandleAsync(ReadingRecorded domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        store.Upsert(new ReadingView(domainEvent.ReadingId.Value, domainEvent.PatientId.Value, domainEvent.Value, domainEvent.OccurredAt));
        return Task.CompletedTask;
    }

    public Task HandleAsync(ReadingErased domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        store.Remove(domainEvent.ReadingId.Value);
        return Task.CompletedTask;
    }
}
