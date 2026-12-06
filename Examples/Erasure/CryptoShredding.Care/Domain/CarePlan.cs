using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Naming;

namespace CryptoShredding.Care;

/// <summary>
/// The care team's plan for a patient. It is state-stored, and the name it copied from the integration
/// event is encrypted in <c>care_plans</c> under the patient's key, so shredding that key reaches this
/// copy too. The context still erases the plan when it hears of the erasure.
/// </summary>
[AggregateName("care-plan")]
public sealed class CarePlan : AggregateRoot<CarePlanId, CarePlanState>
{
    private CarePlan() : base(CarePlanState.Empty)
    {
    }

    public string PatientName => State.PatientName;

    public DateTimeOffset OpenedAt => State.OpenedAt;

    public long Version => State.Version;

    public static CarePlan Open(CarePlanId id, string patientName)
    {
        var carePlan = new CarePlan();
        carePlan.RaiseEvent(new CarePlanOpened(id, patientName, DateTimeOffset.UtcNow));
        return carePlan;
    }

    public void Erase() => RaiseEvent(new CarePlanErased(Id, DateTimeOffset.UtcNow));
}
