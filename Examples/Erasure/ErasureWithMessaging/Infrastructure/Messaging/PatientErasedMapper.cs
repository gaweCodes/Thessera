using ErasureWithMessaging.Contracts;
using GaWeCodes.Thessera.Application.DomainEvents;
using GaWeCodes.Thessera.Application.IntegrationEvents;

namespace ErasureWithMessaging;

/// <summary>
/// Propagates the erasure to every other context. The readings stay out of the contract: they
/// never left the patients context, so nobody else has to erase them.
/// </summary>
public sealed class PatientErasedMapper : IIntegrationEventMapper<PatientErased>
{
    public IReadOnlyCollection<IIntegrationEvent> Map(PatientErased domainEvent, DomainEventMetadata metadata) =>
        [new PatientErasedIntegrationEvent(domainEvent.PatientId.Value, metadata.EventId, metadata.OccurredAt)];
}
