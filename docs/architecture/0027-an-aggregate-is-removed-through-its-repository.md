# 0027 — An aggregate is removed through its repository

- **Status:** Accepted
- **Date:** 2026-12-02

## Context

`IRepository<TAggregate, TKey>` can load an aggregate and add a new one, and nothing else. There is
no way to remove an aggregate, yet a consumer that holds personal data has to be able to erase it
for good — the question raised in issue #35, prompted by a service that must honour a request for
erasure of a person and everything recorded about them.

Without a seam in Thessera a consumer has two ways out, and both break a guarantee:

- **Delete beside the unit of work.** A handler that injects a raw `DbContext` or Marten
  `IDocumentSession` and deletes there commits outside the one transaction that also carries the
  outbox — exactly what `THSS0008` reports ([0018](0018-analyzer-catches-unit-of-work-bypass.md)).
- **Delete outside Thessera.** A script or a separate service deletes rows or streams directly.
  Projections and other services never learn about it, and on the event store a stream deleted
  that way may still be referenced by tag rows and projections.

The two stores also remove differently. On the state store an aggregate is one row graph and
deleting it is ordinary EF Core. On the event store an aggregate *is* its stream; Marten's
`ArchiveStream` only marks it archived and keeps every event, while
`IEventStoreOperations.TombstoneStream` deletes the stream row, its events and its tag rows, queued
until `SaveChangesAsync` like any other operation of the session.

## Decision

Removal is a third operation of the repository:
`IRepository<TAggregate, TKey>.RemoveAsync(TAggregate aggregate, CancellationToken)`. It takes an
aggregate loaded or added in the same scope and, like `AddAsync`, writes nothing — it marks the
aggregate for removal, and the unit of work carries that out when it commits.

At commit the removed aggregate's uncommitted domain events still become `DomainEventEnvelope`s in
the outbox, in the same transaction as the deletion. What happens to the aggregate itself depends
on the store:

- **State store.** `EfCoreUnitOfWork` removes the aggregate's state from the change tracker instead
  of updating it. The `Version` concurrency token
  ([0019](0019-version-must-be-the-concurrency-token.md)) still applies, so a removal that races a
  concurrent change fails as a concurrency conflict and returns a `Failure`
  ([0006](0006-persistence-failures-as-result.md)).
- **Event store.** `MartenUnitOfWork` appends nothing for a removed aggregate and queues
  `TombstoneStream` for its stream key instead. The stream, its events and its tag rows are gone
  when `SaveChangesAsync` returns, together with the outbox rows written in the same call. A command
  that loaded the aggregate before the removal and commits after it must fail as a concurrency
  conflict rather than start a fresh stream under the same key; a test pins that behaviour.

Two rules go with the operation:

- **The aggregate announces its own removal.** Before the handler calls `RemoveAsync`, the
  aggregate raises a domain event of its own — `PersonRemoved`, say — that carries its identity and
  nothing personal. That event is how projections, integration-event mappers and
  domain-event policies ([0028](0028-domain-event-policies-turn-an-event-into-commands.md)) learn
  that the aggregate is gone. Thessera does not raise a generic one, because what a removal means is
  the domain's to say. `RemoveAsync` enforces the presence of an event, not its meaning: it throws
  an `InvalidOperationException` when the aggregate's `DomainEvents` is empty, so a removal without
  any event fails on the first run rather than in production. Which event announces the removal
  remains a convention, documented in the package READMEs.
- **Removing what is already gone is success.** A removal handler that finds no aggregate
  (`GetByIdAsync` returns `null`) returns success. That makes the removal command idempotent, which
  both at-least-once delivery and re-applying erasures after a backup restore depend on.

Re-applying erasures after a restore stays with the consumer. Thessera keeps no list of removed
identities: such a list is itself a record about the people it names, and the consumer decides where
it lives and how long. Re-applying means sending the idempotent removal command once more for each
identity on that list.

## Consequences

- An aggregate is removed the same way on both stores, inside the one transaction that also carries
  its last events, and a handler never has to reach past the unit of work to do it.
- On the event store, removal destroys history. The stream is gone, as-of inspection of it is gone,
  and a read-model rebuild after the removal no longer sees the aggregate. That is the point of an
  erasure, but it also means `RemoveAsync` is the wrong tool for anything that is merely closed,
  cancelled or archived — that remains a state of the aggregate, expressed by a domain event.
- Read models are not cleared by Thessera. Each projection that holds data of the aggregate has to
  handle the removal event and delete its rows; one that does not keeps the data until the read
  model is rebuilt.
- The check catches the forgotten event, not the wrong one. A handler that changes the aggregate
  and then removes it passes the check with an event that does not say "removed"; the aggregate
  then disappears from the store while every projection and every other service keeps what it had.
- The check is a programming error, not an outcome: the exception is not turned into a `Failure`,
  and the command fails with it.
- `IRepository<TAggregate, TKey>` gains a member. Every type implementing it outside Thessera — a
  test fake, typically — stops compiling. The member goes into `PublicAPI.Unshipped.txt`; no stable
  release has shipped yet, so it lands in 1.0.0 rather than forcing a major version
  ([0025](0025-a-stable-release-promotes-the-public-surface.md)).
- Removing one aggregate removes one aggregate. Whatever depends on it in other aggregates is
  removed by its own command — see [0028](0028-domain-event-policies-turn-an-event-into-commands.md).
  Personal data that rests in queues and dead-letter storage is bounded by retention — see
  [0029](0029-dead-letters-expire.md).

## Alternatives considered

**A separate eraser service beside the repository.** Rejected: it would either open its own
transaction, which is the unit-of-work bypass `THSS0008` exists to catch, or reach into the unit of
work through a second door, which leaves two ways to change an aggregate where one is enough.

**`RemoveAsync(TKey id)`, removing by identity without loading.** Rejected: an aggregate that is not
loaded cannot raise its removal event, and on the state store there is no version to check the
removal against.

**Archiving instead of deleting.** Rejected for erasure: Marten's `ArchiveStream` keeps every event,
and a soft-delete flag on a state row keeps every column. Both remain available to a consumer for
what is genuinely an archive.

**Crypto-shredding** — encrypting personal fields with a per-person key and deleting the key.
Rejected as Thessera's answer: it leaves every row and event in place, makes every reader depend on
key management, and the consumer that raised the question chose physical deletion. Nothing here
prevents a consumer from shredding on top.

**A marker interface for removal events, required by `RemoveAsync`.** Rejected although it is the
stricter check: it would catch the wrong event as well as the missing one, but it adds a framework
type to the domain's events, new public surface in `Domain`, and an empty interface that needs one
more `CA1040` suppression. The check on `DomainEvents` catches the more common mistake without any
of that.

**Leaving the removal event a pure convention.** Rejected: an erasure that forgets it fails
silently and leaves personal data in every read model, which is exactly the outcome erasure exists
to prevent.

**A generic `AggregateRemoved` event raised by Thessera.** Rejected: it would be an event the
domain never declared, under a name the domain does not own, and projections would have to
recognise removals by a framework type rather than by the domain's own language.
