using GaWeCodes.Thessera.Application.IntegrationEvents;
using GaWeCodes.Thessera.Domain.Privacy;

namespace CryptoShredding.Contracts;

/// <summary>
/// A patient was registered. Unlike the key-only contract of <c>ErasureWithMessaging</c>, it carries
/// the name: the field is encrypted with the patient's key on its way through the outbox and the
/// broker, and every receiver decrypts it with the owner's key for as long as that key exists.
/// </summary>
[IntegrationEventTopic("patients.patient-registered")]
public sealed record PatientRegisteredIntegrationEvent(
    [property: DataSubject] Guid PatientId,
    [property: PersonalData(Fallback = "[erased]")] string Name,
    Guid EventId,
    DateTimeOffset OccurredAt) : IIntegrationEvent;

/// <summary>
/// A patient was erased. Shredding the key does not reach what a receiver copied out of an event,
/// so every subscriber that kept data about the patient still erases its own copy.
/// </summary>
[IntegrationEventTopic("patients.patient-erased")]
public sealed record PatientErasedIntegrationEvent(Guid PatientId, Guid EventId, DateTimeOffset OccurredAt) : IIntegrationEvent;
