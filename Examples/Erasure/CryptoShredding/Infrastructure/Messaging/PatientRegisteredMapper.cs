using CryptoShredding.Contracts;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.IntegrationEvents;

namespace CryptoShredding;

/// <summary>
/// Publishes the registration with the patient's name. The name leaves the service encrypted, so the
/// care context's copy of the message is shredded together with the patient's own events.
/// </summary>
public sealed class PatientRegisteredMapper : IIntegrationEventMapper<PatientRegistered>
{
    public IReadOnlyCollection<IIntegrationEvent> Map(PatientRegistered domainEvent, DomainEventMetadata metadata) =>
        [new PatientRegisteredIntegrationEvent(domainEvent.PatientId.Value, domainEvent.Name, metadata.EventId, metadata.OccurredAt)];
}
