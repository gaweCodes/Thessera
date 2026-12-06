using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Privacy;

namespace CryptoShredding.Care;

[EventName("care-plan-opened-v1")]
public sealed record CarePlanOpened(
    [property: DataSubject] CarePlanId CarePlanId,
    [property: PersonalData(Fallback = "[erased]")] string PatientName,
    DateTimeOffset OccurredAt) : DomainEvent;

[EventName("care-plan-erased-v1")]
public sealed record CarePlanErased(CarePlanId CarePlanId, DateTimeOffset OccurredAt) : DomainEvent;
