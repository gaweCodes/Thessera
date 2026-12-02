using GaWeCodes.Thessera.Application.IntegrationEvents;

namespace ErasureWithMessaging.Contracts;

/// <summary>
/// A patient was registered. Carries the key only, never the name: whatever crosses the broker is
/// copied into every subscriber, and each copy would have to be erased again.
/// </summary>
[IntegrationEventTopic("patients.patient-registered")]
public sealed record PatientRegisteredIntegrationEvent(Guid PatientId, Guid EventId, DateTimeOffset OccurredAt) : IIntegrationEvent;

/// <summary>
/// A patient was erased. Every subscriber that keeps data about the patient erases its own copy.
/// </summary>
[IntegrationEventTopic("patients.patient-erased")]
public sealed record PatientErasedIntegrationEvent(Guid PatientId, Guid EventId, DateTimeOffset OccurredAt) : IIntegrationEvent;
