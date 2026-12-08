using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Privacy;

namespace CryptoShredding.Care;

public sealed record CarePlanState(
    [property: DataSubject] CarePlanId Id,
    [property: PersonalData(Fallback = "[erased]")] string PatientName,
    DateTimeOffset OpenedAt)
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
        CarePlanErased => this,
        _ => this,
    };
}
