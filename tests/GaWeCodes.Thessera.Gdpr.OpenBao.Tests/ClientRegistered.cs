using GaWeCodes.Thessera.Domain.Entities;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Privacy;

namespace GaWeCodes.Thessera.Tests;

public readonly record struct ClientId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}

[EventName("client-registered-v1")]
public sealed record ClientRegistered(
    [property: DataSubject] ClientId ClientId,
    [property: PersonalData] string Name) : DomainEvent;
