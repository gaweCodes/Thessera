using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;

namespace ErasureWithMessaging;

[EventName("reading-recorded-v1")]
public sealed record ReadingRecorded(ReadingId ReadingId, PatientId PatientId, int Value, DateTimeOffset OccurredAt) : DomainEvent;

[EventName("reading-erased-v1")]
public sealed record ReadingErased(ReadingId ReadingId, PatientId PatientId, DateTimeOffset OccurredAt) : DomainEvent;
