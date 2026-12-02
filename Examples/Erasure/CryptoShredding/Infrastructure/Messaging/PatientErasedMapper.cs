using CryptoShredding.Contracts;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.IntegrationEvents;

namespace CryptoShredding;

public sealed class PatientErasedMapper : IIntegrationEventMapper<PatientErased>
{
    public IReadOnlyCollection<IIntegrationEvent> Map(PatientErased domainEvent, DomainEventMetadata metadata) =>
        [new PatientErasedIntegrationEvent(domainEvent.PatientId.Value, metadata.EventId, metadata.OccurredAt)];
}
