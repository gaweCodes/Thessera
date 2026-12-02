using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging.Care;

/// <summary>
/// What the care team writes down about a patient. It is personal data the patients context never
/// sees, so the patients context cannot erase it — only this context can, once it hears of the erasure.
/// </summary>
[AggregateName("care-plan")]
public sealed class CarePlan : AggregateRoot<CarePlanId, CarePlanState>
{
    private CarePlan() : base(CarePlanState.Empty)
    {
    }

    public string? Note => State.Note;

    public DateTimeOffset OpenedAt => State.OpenedAt;

    public long Version => State.Version;

    public static CarePlan Open(CarePlanId id)
    {
        var carePlan = new CarePlan();
        carePlan.RaiseEvent(new CarePlanOpened(id, DateTimeOffset.UtcNow));
        return carePlan;
    }

    public void WriteNote(string note)
    {
        RuleChecker.CheckValidationRule(new CareNoteMustNotBeEmpty(note));
        RaiseEvent(new CareNoteWritten(Id, note.Trim(), DateTimeOffset.UtcNow));
    }

    public void Erase() => RaiseEvent(new CarePlanErased(Id, DateTimeOffset.UtcNow));
}
