using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Events;

namespace CryptoShredding.Care;

public sealed record CarePlanState(CarePlanId Id, string PatientName, DateTimeOffset OpenedAt)
    : AggregateState<CarePlanState, CarePlanId>
{
    public static CarePlanState Empty => new(default, string.Empty, DateTimeOffset.MinValue);

    public override CarePlanState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        CarePlanOpened opened => this with
        {
            Id = opened.CarePlanId,
            PatientName = opened.PatientName,
            OpenedAt = opened.OccurredAt,
        },
        _ => this,
    };
}
