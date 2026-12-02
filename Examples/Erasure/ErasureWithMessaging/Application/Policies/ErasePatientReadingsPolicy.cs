using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;

namespace ErasureWithMessaging;

/// <summary>
/// Carries a patient's erasure to every reading it owned. The list comes from the event itself, not
/// from a lookup, because by the time this runs the patient's row is already gone.
/// </summary>
public sealed class ErasePatientReadingsPolicy : IDomainEventPolicy<PatientErased>
{
    public IEnumerable<ICommand> Decide(PatientErased domainEvent, DomainEventMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        return [.. domainEvent.ReadingIds.Select(readingId => new EraseReading(readingId.Value))];
    }
}
