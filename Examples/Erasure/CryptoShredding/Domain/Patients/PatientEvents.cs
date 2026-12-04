using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Privacy;

namespace CryptoShredding;

/// <summary>
/// The patient's state is personal, so its events have to carry the data. Each marked field is stored
/// encrypted with the key of the <see cref="DataSubjectAttribute"/> and reads as its fallback once
/// that key is deleted.
/// </summary>
[EventName("patient-registered-v1")]
public sealed record PatientRegistered(
    [property: DataSubject] PatientId PatientId,
    [property: PersonalData(Fallback = "[erased]")] string Name,
    [property: PersonalData(Fallback = "1900-01-01")] DateOnly BirthDate,
    DateTimeOffset OccurredAt) : DomainEvent;

[EventName("weight-recorded-v1")]
public sealed record WeightRecorded(
    [property: DataSubject] PatientId PatientId,
    [property: PersonalData] decimal Kilograms,
    DateTimeOffset OccurredAt) : DomainEvent;

/// <summary>
/// Carries the pseudonym of a login now pointing to the patient. The pseudonym is not encrypted:
/// erasing the patient has to find the login even after the patient's key is gone, and the pseudonym
/// reveals nothing without its secret.
/// </summary>
[EventName("patient-login-added-v1")]
public sealed record PatientLoginAdded(PatientId PatientId, LoginKey Login, DateTimeOffset OccurredAt) : DomainEvent;

[EventName("patient-login-removed-v1")]
public sealed record PatientLoginRemoved(PatientId PatientId, LoginKey Login, DateTimeOffset OccurredAt) : DomainEvent;

/// <summary>
/// Carries no personal data on purpose: it is raised again whenever a restored stream is erased, and
/// by then the key that would encrypt a marked field is gone. It lists the patient's logins so that a
/// policy can remove them without a lookup.
/// </summary>
[EventName("patient-erased-v1")]
public sealed record PatientErased(PatientId PatientId, IReadOnlyList<LoginKey> Logins, DateTimeOffset OccurredAt) : DomainEvent;
