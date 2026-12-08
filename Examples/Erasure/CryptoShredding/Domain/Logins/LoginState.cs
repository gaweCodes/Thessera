using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Events;

namespace CryptoShredding;

public sealed record LoginState(LoginKey Id, PatientId PatientId) : AggregateState<LoginState, LoginKey>
{
    public static LoginState Empty => new(default, default);

    public override LoginState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        LoginLinked linked => this with { Id = linked.Login, PatientId = linked.PatientId },
        LoginUnlinked => this,
        _ => this,
    };
}
