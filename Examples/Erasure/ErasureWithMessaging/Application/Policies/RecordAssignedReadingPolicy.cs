using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;

namespace ErasureWithMessaging;

/// <summary>
/// Turns an assigned reading into its own event-sourced stream. The patient lives on EF Core and the
/// reading on Marten, so no single handler may write both; the policy carries the decision across.
/// </summary>
public sealed class RecordAssignedReadingPolicy : IDomainEventPolicy<ReadingAssigned>
{
    public IEnumerable<ICommand> Decide(ReadingAssigned domainEvent, DomainEventMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        yield return new CreateReading(domainEvent.ReadingId.Value, domainEvent.PatientId.Value, domainEvent.Value);
    }
}
