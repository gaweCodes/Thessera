using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Events;

namespace ErasureWithMessaging;

public sealed record ReadingReference(ReadingId Id, DateTimeOffset AssignedAt);

public sealed record PatientState(PatientId Id, string Name, DateTimeOffset RegisteredAt)
    : AggregateState<PatientState, PatientId>
{
    public IReadOnlyCollection<ReadingReference> Readings { get; init; } = new List<ReadingReference>();

    public static PatientState Empty => new(default, string.Empty, DateTimeOffset.MinValue);

    public override PatientState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        PatientRegistered registered => this with
        {
            Id = registered.PatientId,
            Name = registered.Name,
            RegisteredAt = registered.OccurredAt,
        },
        ReadingAssigned assigned => this with
        {
            Readings = Readings.Append(new ReadingReference(assigned.ReadingId, assigned.OccurredAt)).ToList(),
        },
        PatientErased => this,
        _ => this,
    };
}
