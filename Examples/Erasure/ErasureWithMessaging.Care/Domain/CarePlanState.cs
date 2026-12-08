using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Events;

namespace ErasureWithMessaging.Care;

public sealed record CarePlanState(CarePlanId Id, string? Note, DateTimeOffset OpenedAt)
    : AggregateState<CarePlanState, CarePlanId>
{
    public static CarePlanState Empty => new(default, null, DateTimeOffset.MinValue);

    public override CarePlanState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        CarePlanOpened opened => this with { Id = opened.CarePlanId, OpenedAt = opened.OccurredAt },
        CareNoteWritten written => this with { Note = written.Note },
        CarePlanErased => this,
        _ => this,
    };
}
