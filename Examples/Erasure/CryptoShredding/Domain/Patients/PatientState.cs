using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Events;

namespace CryptoShredding;

public sealed record PatientState(PatientId Id, string Name, DateOnly BirthDate, decimal? Kilograms, IReadOnlyList<LoginKey> Logins)
    : AggregateState<PatientState, PatientId>
{
    public static PatientState Empty => new(default, string.Empty, DateOnly.MinValue, null, []);

    public override PatientState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        PatientRegistered registered => this with
        {
            Id = registered.PatientId,
            Name = registered.Name,
            BirthDate = registered.BirthDate,
        },
        WeightRecorded recorded => this with { Kilograms = recorded.Kilograms },
        PatientLoginAdded added => this with { Logins = [.. Logins, added.Login] },
        PatientLoginRemoved removed => this with { Logins = [.. Logins.Where(login => login != removed.Login)] },
        PatientErased => this,
        _ => this,
    };
}
