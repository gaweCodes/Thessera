using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;

namespace CryptoShredding;

/// <summary>
/// Carries the login's pseudonym, not its issuer and subject, so nothing in it needs encrypting.
/// </summary>
[EventName("login-linked-v1")]
public sealed record LoginLinked(LoginKey Login, PatientId PatientId, DateTimeOffset OccurredAt) : DomainEvent;

[EventName("login-unlinked-v1")]
public sealed record LoginUnlinked(LoginKey Login, PatientId PatientId, DateTimeOffset OccurredAt) : DomainEvent;
