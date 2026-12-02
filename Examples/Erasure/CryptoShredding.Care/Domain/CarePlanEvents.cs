using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;

namespace CryptoShredding.Care;

[EventName("care-plan-opened-v1")]
public sealed record CarePlanOpened(CarePlanId CarePlanId, string PatientName, DateTimeOffset OccurredAt) : DomainEvent;

[EventName("care-plan-erased-v1")]
public sealed record CarePlanErased(CarePlanId CarePlanId, DateTimeOffset OccurredAt) : DomainEvent;
