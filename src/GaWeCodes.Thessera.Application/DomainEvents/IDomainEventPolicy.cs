using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Domain.Events;

namespace GaWeCodes.Thessera.Application.DomainEvents;

/// <summary>
/// Reacts to one domain event by deciding which commands to send — "whenever this event, then
/// these commands".
/// </summary>
/// <typeparam name="TDomainEvent">The event this policy reacts to.</typeparam>
/// <remarks>
/// A policy runs after the transaction that raised the event has committed, on a durable queue of
/// its own, and every command it decides is sent in a scope and a transaction of its own. The
/// aggregates involved therefore become consistent eventually, not at the first commit. Running on
/// a durable queue is a runtime-dependent guarantee; see "What this package promises" in the package
/// README.
/// <para>
/// When any of the commands fails, all of them are sent again on the retry — commands sent by a
/// policy must be idempotent.
/// </para>
/// </remarks>
public interface IDomainEventPolicy<in TDomainEvent>
    where TDomainEvent : IDomainEvent
{
    /// <summary>
    /// Decides which commands follow from the event.
    /// </summary>
    /// <param name="domainEvent">The event that happened.</param>
    /// <param name="metadata">Its context.</param>
    /// <returns>The commands to send; none when the event calls for nothing.</returns>
    /// <remarks>
    /// Only decide here: do not send, load or write anything. The commands are produced again each
    /// time the event is handled, with the code deployed at that time.
    /// </remarks>
    IEnumerable<ICommand> Decide(TDomainEvent domainEvent, DomainEventMetadata metadata);
}
