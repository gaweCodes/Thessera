using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging;

/// <summary>
/// One measurement of a patient, event-sourced on Marten, the host's ancillary store. Its stream
/// holds the value; erasing the reading deletes the whole stream, history included.
/// </summary>
[AggregateName("reading")]
public sealed class Reading : EventSourcedAggregateRoot<ReadingId, ReadingState>
{
    private Reading() : base(ReadingState.Empty)
    {
    }

    public PatientId PatientId => State.PatientId;

    public int Value => State.Value;

    public DateTimeOffset RecordedAt => State.RecordedAt;

    public long Version => State.Version;

    public static Reading Record(ReadingId id, PatientId patientId, int value)
    {
        RuleChecker.CheckValidationRule(new ReadingValueMustBePositive(value));

        var reading = new Reading();
        reading.RaiseEvent(new ReadingRecorded(id, patientId, value, DateTimeOffset.UtcNow));
        return reading;
    }

    public void Erase() => RaiseEvent(new ReadingErased(Id, PatientId, DateTimeOffset.UtcNow));
}
