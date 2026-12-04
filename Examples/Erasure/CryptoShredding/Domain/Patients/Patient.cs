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

    /// <summary>
    /// The pseudonyms of every login pointing to the patient. Used only to remove them with the
    /// patient; signing in always goes through the login's own key.
    /// </summary>
    public IReadOnlyList<LoginKey> Logins => State.Logins;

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
    /// Lists a login that now points to the patient. Listing one that is already listed changes
    /// nothing, because the policy that adds it may run more than once.
    /// </summary>
    public void AddLogin(LoginKey login)
    {
        if (!State.Logins.Contains(login))
        {
            RaiseEvent(new PatientLoginAdded(Id, login, DateTimeOffset.UtcNow));
        }
    }

    public void RemoveLogin(LoginKey login)
    {
        if (State.Logins.Contains(login))
        {
            RaiseEvent(new PatientLoginRemoved(Id, login, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>
    /// Announces the erasure; the caller then removes the stream through its repository.
    /// </summary>
    public void Erase() => RaiseEvent(new PatientErased(Id, State.Logins, DateTimeOffset.UtcNow));
}
