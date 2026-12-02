using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;

namespace ErasureWithMessaging.Care;

[EventName("care-plan-opened-v1")]
public sealed record CarePlanOpened(CarePlanId CarePlanId, DateTimeOffset OccurredAt) : DomainEvent;

[EventName("care-note-written-v1")]
public sealed record CareNoteWritten(CarePlanId CarePlanId, string Note, DateTimeOffset OccurredAt) : DomainEvent;

[EventName("care-plan-erased-v1")]
public sealed record CarePlanErased(CarePlanId CarePlanId, DateTimeOffset OccurredAt) : DomainEvent;
