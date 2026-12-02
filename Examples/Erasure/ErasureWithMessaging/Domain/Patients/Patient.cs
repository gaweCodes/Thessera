using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging;

/// <summary>
/// The person whose data is erased. State-stored on EF Core, the host's main store: one row in
/// <c>patients</c> plus one row per assigned reading in <c>patient_readings</c>. The patient owns
/// the list of its readings, so it is the one place that knows what an erasure has to reach.
/// </summary>
[AggregateName("patient")]
public sealed class Patient : AggregateRoot<PatientId, PatientState>
{
    private Patient() : base(PatientState.Empty)
    {
    }

    public string Name => State.Name;

    public DateTimeOffset RegisteredAt => State.RegisteredAt;

    public IReadOnlyCollection<ReadingReference> Readings => State.Readings;

    public long Version => State.Version;

    public static Patient Register(PatientId id, string name)
    {
        RuleChecker.CheckValidationRule(new PatientNameMustNotBeEmpty(name));

        var patient = new Patient();
        patient.RaiseEvent(new PatientRegistered(id, name.Trim(), DateTimeOffset.UtcNow));
        return patient;
    }

    /// <summary>
    /// Assigns a new reading to this patient. The reading itself is recorded afterwards, by a policy,
    /// in the event store - the patient only hands out its identity and remembers it.
    /// </summary>
    public ReadingId AssignReading(int value)
    {
        RuleChecker.CheckValidationRule(new ReadingValueMustBePositive(value));

        var readingId = new ReadingId(Guid.NewGuid());
        RaiseEvent(new ReadingAssigned(Id, readingId, value, DateTimeOffset.UtcNow));
        return readingId;
    }

    /// <summary>
    /// Announces the erasure. The event names every reading the patient owns, so that a policy can
    /// erase them too; the caller then removes the patient through its repository.
    /// </summary>
    public void Erase() =>
        RaiseEvent(new PatientErased(Id, [.. State.Readings.Select(reading => reading.Id)], DateTimeOffset.UtcNow));
}
