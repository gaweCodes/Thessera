using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;

namespace ErasureWithMessaging;

[EventName("patient-registered-v1")]
public sealed record PatientRegistered(PatientId PatientId, string Name, DateTimeOffset OccurredAt) : DomainEvent;

[EventName("reading-assigned-v1")]
public sealed record ReadingAssigned(PatientId PatientId, ReadingId ReadingId, int Value, DateTimeOffset OccurredAt) : DomainEvent;

[EventName("patient-erased-v1")]
public sealed record PatientErased(PatientId PatientId, IReadOnlyList<ReadingId> ReadingIds, DateTimeOffset OccurredAt) : DomainEvent;
