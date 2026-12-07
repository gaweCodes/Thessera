using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Entities;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Privacy;

namespace GaWeCodes.Thessera.Tests;

public readonly record struct PatientId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}

[EventName("patient-registered-v1")]
public sealed record PatientRegistered(
    [property: DataSubject] PatientId PatientId,
    [property: PersonalData] string Name,
    [property: PersonalData(Fallback = "erased")] string? Email) : DomainEvent;

[EventName("patient-removed-v1")]
public sealed record PatientRemoved(PatientId PatientId) : DomainEvent;

[EventName("patient-photographed-v1")]
public sealed record PatientPhotographed(
    [property: DataSubject] PatientId PatientId,
    [property: PersonalData] ReadOnlyMemory<byte> Photo) : DomainEvent;

public sealed record PatientState(PatientId Id, string? Name) : AggregateState<PatientState, PatientId>
{
    public static PatientState Empty => new(new PatientId(Guid.Empty), null);

    public override PatientState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        PatientRegistered registered => this with { Id = registered.PatientId, Name = registered.Name },
        _ => this,
    };
}

[AggregateName("patient")]
public sealed class Patient : EventSourcedAggregateRoot<PatientId, PatientState>
{
    private Patient() : base(PatientState.Empty)
    {
    }

    public string? Name => State.Name;

    public static Patient Register(PatientId id, string name, string? email)
    {
        var patient = new Patient();
        patient.RaiseEvent(new PatientRegistered(id, name, email));
        return patient;
    }

    public void Remove() => RaiseEvent(new PatientRemoved(Id));
}
