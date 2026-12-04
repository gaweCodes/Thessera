using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.DomainEvents;

namespace CryptoShredding;

/// <summary>
/// Lists a newly linked login on its patient. The login and the patient are separate aggregates, so no
/// single handler may write both; the policy carries the decision across.
/// </summary>
public sealed class ListLoginOnPatientPolicy : IDomainEventPolicy<LoginLinked>
{
    public IEnumerable<ICommand> Decide(LoginLinked domainEvent, DomainEventMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        yield return new AddPatientLogin(domainEvent.PatientId.Value, domainEvent.Login.Value);
    }
}

/// <summary>
/// Takes a removed login off its patient's list, after it was re-keyed under a newer secret or removed
/// with its patient.
/// </summary>
public sealed class UnlistLoginOnPatientPolicy : IDomainEventPolicy<LoginUnlinked>
{
    public IEnumerable<ICommand> Decide(LoginUnlinked domainEvent, DomainEventMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        yield return new RemovePatientLogin(domainEvent.PatientId.Value, domainEvent.Login.Value);
    }
}

/// <summary>
/// Carries a patient's erasure to every login pointing to it. The list comes from the event itself, not
/// from a lookup, because by the time this runs the patient's stream is already gone.
/// </summary>
public sealed class RemovePatientLoginsPolicy : IDomainEventPolicy<PatientErased>
{
    public IEnumerable<ICommand> Decide(PatientErased domainEvent, DomainEventMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        return [.. domainEvent.Logins.Select(login => new RemoveLogin(login.Value))];
    }
}
