using ErasureWithMessaging.Contracts;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.IntegrationEvents;

namespace ErasureWithMessaging;

/// <summary>
/// Publishes the registration by key only. The patient's name stays in the patients context.
/// </summary>
public sealed class PatientRegisteredMapper : IIntegrationEventMapper<PatientRegistered>
{
    public IReadOnlyCollection<IIntegrationEvent> Map(PatientRegistered domainEvent, DomainEventMetadata metadata) =>
        [new PatientRegisteredIntegrationEvent(domainEvent.PatientId.Value, metadata.EventId, metadata.OccurredAt)];
}
