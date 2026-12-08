using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Events;

namespace ErasureWithMessaging;

public sealed record ReadingState(ReadingId Id, PatientId PatientId, int Value, DateTimeOffset RecordedAt)
    : AggregateState<ReadingState, ReadingId>
{
    public static ReadingState Empty => new(default, default, 0, DateTimeOffset.MinValue);

    public override ReadingState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        ReadingRecorded recorded => this with
        {
            Id = recorded.ReadingId,
            PatientId = recorded.PatientId,
            Value = recorded.Value,
            RecordedAt = recorded.OccurredAt,
        },
        ReadingErased => this,
        _ => this,
    };
}
