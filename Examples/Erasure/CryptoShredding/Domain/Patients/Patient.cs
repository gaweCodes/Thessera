using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Rules;

namespace CryptoShredding;

/// <summary>
/// The person whose data is crypto-shredded. Event-sourced on Marten, the host's main store: its name,
/// birth date and weight live in its events, which is exactly what <c>RemoveAsync</c> alone cannot
/// reach once a backup or another service holds a copy.
/// </summary>
[AggregateName("patient")]
public sealed class Patient : EventSourcedAggregateRoot<PatientId, PatientState>
{
    private Patient() : base(PatientState.Empty)
    {
    }

    public string Name => State.Name;

    public DateOnly BirthDate => State.BirthDate;

    public decimal? Kilograms => State.Kilograms;

    public long Version => State.Version;

    public static Patient Register(PatientId id, string name, DateOnly birthDate)
    {
        RuleChecker.CheckValidationRule(new PatientNameMustNotBeEmpty(name));

        var patient = new Patient();
        patient.RaiseEvent(new PatientRegistered(id, name.Trim(), birthDate, DateTimeOffset.UtcNow));
        return patient;
    }

    public void RecordWeight(decimal kilograms)
    {
        RuleChecker.CheckValidationRule(new WeightMustBePositive(kilograms));
        RaiseEvent(new WeightRecorded(Id, kilograms, DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Announces the erasure; the caller then removes the stream through its repository.
    /// </summary>
    public void Erase() => RaiseEvent(new PatientErased(Id, DateTimeOffset.UtcNow));
}
