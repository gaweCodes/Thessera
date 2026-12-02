using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Events;

namespace CryptoShredding;

public sealed record PatientState(PatientId Id, string Name, DateOnly BirthDate, decimal? Kilograms)
    : AggregateState<PatientState, PatientId>
{
    public static PatientState Empty => new(default, string.Empty, DateOnly.MinValue, null);

    public override PatientState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        PatientRegistered registered => this with
        {
            Id = registered.PatientId,
            Name = registered.Name,
            BirthDate = registered.BirthDate,
        },
        WeightRecorded recorded => this with { Kilograms = recorded.Kilograms },
        _ => this,
    };
}
