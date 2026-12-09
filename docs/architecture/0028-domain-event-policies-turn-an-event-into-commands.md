# 0028 — A domain-event policy turns an event into commands, on its own queue

- **Status:** Superseded by [0039](0039-an-erased-data-subject-is-an-expected-failure.md) for a
  command that ends in the erased-subject failure, which is not retried, and by
  [0044](0044-a-retried-policy-skips-the-commands-that-already-committed.md) for a command that
  already committed, which a retry skips; unchanged otherwise.
- **Date:** 2026-12-02

## Context

Removing one aggregate rarely removes everything about a person. Measurements, appointments or
notes about them are aggregates of their own, and each has to go too. More generally: something
that happened to one aggregate decides that something must happen to others.

Thessera has no place to say that within one bounded context:

- **One command, one transaction, one aggregate.** A handler could load and change several
  aggregates in one command, but that couples their consistency boundaries, and once they are
  routed to different stores it is refused outright
  ([0016](0016-one-store-per-aggregate-not-per-host.md)).
- **Projections write read models.** `IProjectionHandler<TDomainEvent>` runs after the commit, but
  it is meant to write a read model; a projection that sends commands through `ISender` would share
  its scope — and with it the `DbContext` or `IDocumentSession` and the aggregate tracker — with
  every command it sends.
- **Integration events do not come back.** A context's own integration events are discarded by
  `OwnContextIntegrationEventFilter`, so a service cannot react to itself through the broker.
- **The caller can orchestrate**, sending one command per aggregate, but then the erasure is only
  complete if the caller survives to the end.

The established answer is the *policy* from Event Storming — "whenever this event, then that
command" — with the aggregates involved made consistent eventually rather than in one transaction.
The stateful variant, a process manager or saga, is needed only where a reaction depends on more
than the one event in front of it.

## Decision

A **domain-event policy** reacts to one domain event by deciding which commands to send:

```csharp
public interface IDomainEventPolicy<in TDomainEvent> where TDomainEvent : IDomainEvent
{
    IEnumerable<ICommand> Decide(TDomainEvent domainEvent, DomainEventMetadata metadata);
}
```

It lives in `GaWeCodes.Thessera.Application.DomainEvents`, beside `IProjectionHandler<TDomainEvent>`,
and is discovered by `AddHandlersFrom` like a projection handler — scoped, and any number per event
type. `Decide` is synchronous and only decides: it does not send, load or write anything. The
return type admits `ICommand` and not `ICommand<TResult>`, because a policy has nobody to hand a
result to.

Policies are delivered like projections, on a queue of their own:

- `DomainEventEnvelopeHandler` forwards a `PolicyEnvelope` beside the `ProjectionEnvelope` to the
  durable local queue `thessera-policies`, partitioned by `<aggregate-name>/<id>` like the other two.
- **Only the domain-event envelope is persisted.** The commands are produced when the message is
  handled, never stored, so commands do not become a persisted format and stay free to change like
  any other in-process type. The one persisted shape remains the domain event, governed by
  [0021](0021-a-stored-domain-event-changes-only-by-addition.md).
- When the message is handled, a `PolicyRunner` in `Core` — the counterpart of `ProjectionRunner` —
  unwraps the event, calls `Decide` on every policy registered for its runtime type, and sends
  **each command through `ISender` from a DI scope of its own**. Every command therefore gets its
  own unit of work and its own transaction, exactly as if it had come in through an endpoint.
- Every command is attempted even when an earlier one failed. If any of them returned a `Failure`
  or threw, the message fails once all have run. It is then retried under the existing error policy
  and ends in the error queue, where the dead-letter health check reports it.

## Consequences

- Dependent aggregates are changed by their own commands, in their own transactions, routed to
  whichever store claims them. The context is consistent eventually, not at the commit of the first
  command.
- A retry sends every command of the message again, including those that already succeeded.
  Commands sent by a policy must therefore be idempotent — which at-least-once delivery already
  demands, and which a removal command that treats "already gone" as success
  ([0027](0027-an-aggregate-is-removed-through-its-repository.md)) satisfies.
- A partial outcome is possible and visible: some commands committed, one did not, and the message
  sits in the error queue until it is replayed. Once dead letters expire
  ([0029](0029-dead-letters-expire.md)), an unattended failure is eventually lost; the health check
  is what keeps that from happening silently.
- `Decide` runs at handling time with the code deployed then, not with the code that raised the
  event. A message replayed after a deploy is decided by the new policy.
- Commands sent by a policy raise events that may trigger further policies. A loop between them is
  the consumer's to avoid; Thessera does not detect one.
- A policy is not a way to reach another service. Across bounded contexts the answer stays an
  integration event.
- Policies need what projections need: the Wolverine runtime and a store for the durable queue.
  `IDomainEventPolicy<TDomainEvent>` is new public surface in `Application` and goes into
  `PublicAPI.Unshipped.txt`.

## Alternatives considered

**A process manager or saga.** Rejected for now: it keeps state of its own, which is a persisted
format with a lifecycle and a correlation key. Erasure and most "whenever X, then Y" reactions need
none of that, because the one event carries everything the decision needs.

**Persisting the commands.** Rejected: storing the decided commands instead of the event would
retry exactly what was decided, but every command type would become a persisted contract with a
stable name, changed only by addition, like a domain event. Persisting the event keeps that cost
where it is already paid.

**A policy that sends through `ISender` itself.** Rejected: every command would share the policy's
scope — one `DbContext` or `IDocumentSession`, one aggregate tracker — so the units of work of
different commands would see each other's changes, and a failure in one could leave tracked state
behind for the next.

**Running policies on the domain-event queue.** Rejected for the same reason projections have their
own queue: a slow or failing policy would hold up integration events, and its retry would run the
integration-event mappers again.

**Running policies inside the originating transaction**, as in-process domain-event handlers.
Rejected: it puts several aggregates into one transaction, which is what this record set out to
avoid, and is impossible across stores.

**Using an integration event within the own context.** Rejected: the context filters its own
integration events out by design, and an internal reaction should not depend on a broker or be
published to other services as a contract.

**Orchestration by the caller.** Rejected as the mechanism: it leaves the outcome to a process that
may stop half-way, with no durable record of what remains to be done.
