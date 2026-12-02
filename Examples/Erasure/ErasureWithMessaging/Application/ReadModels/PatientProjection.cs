using GaWeCodes.Thessera.Application.DomainEvents;

namespace ErasureWithMessaging;

/// <summary>
/// Keeps <see cref="IPatientReadModelStore"/> current. Every step is idempotent, because a projection
/// may see the same event again after a retry.
/// </summary>
public sealed class PatientProjection(IPatientReadModelStore store)
    : IProjectionHandler<PatientRegistered>,
      IProjectionHandler<ReadingAssigned>,
      IProjectionHandler<PatientErased>
{
    public Task HandleAsync(PatientRegistered domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        if (store.Find(domainEvent.PatientId.Value) is null)
        {
            store.Upsert(new PatientView(domainEvent.PatientId.Value, domainEvent.Name, domainEvent.OccurredAt, []));
        }

        return Task.CompletedTask;
    }

    public Task HandleAsync(ReadingAssigned domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        if (store.Find(domainEvent.PatientId.Value) is { } view && !view.ReadingIds.Contains(domainEvent.ReadingId.Value))
        {
            store.Upsert(view with { ReadingIds = [.. view.ReadingIds, domainEvent.ReadingId.Value] });
        }

        return Task.CompletedTask;
    }

    public Task HandleAsync(PatientErased domainEvent, DomainEventMetadata metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        store.Remove(domainEvent.PatientId.Value);
        return Task.CompletedTask;
    }
}
