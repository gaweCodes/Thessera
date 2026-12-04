# 0033 — A command handler may read a read model for input to its one aggregate

- **Status:** Accepted
- **Date:** 2026-12-04

## Context

A command changes one aggregate: `THSS0007` refuses a handler that injects repositories of two
aggregate types ([0016](0016-one-store-per-aggregate-not-per-host.md)), and `THSS0008` refuses one
that reaches the write session of a store around the repository
([0018](0018-analyzer-catches-unit-of-work-bypass.md)). Some decisions of that one aggregate still
need a value another aggregate owns.

A concrete case: a body measurement is recorded for a calendar day, and which day it is depends on
the person's time zone. The time zone lives on the person; the measurement history is a separate
aggregate, possibly in another store. The handler that records the measurement needs the time zone
without loading or changing the person.

Neither rule forbids reading. Vernon's rule limits a transaction to *modifying* one aggregate, and
the application service resolves what the aggregate needs before calling it. A read model already
holds the value, kept current by a projection — eventually, not at the commit of the person's
change. Thessera neither showed nor ruled out reading it from a command handler.

## Decision

A command handler may read a read model to obtain input for its one aggregate, through a narrow
interface of the application layer injected into its constructor:

```csharp
public interface IPersonTimeZones
{
    Task<string?> FindAsync(PersonId person, CancellationToken cancellationToken);
}
```

The limits that make this safe:

- **Only reading.** The interface has no method that writes, and every change still goes through
  the one `IRepository<TAggregate, TKey>`. Its implementation is infrastructure: it reads without
  tracking — `AsNoTracking()` on EF Core, `IQuerySession` on Marten — so nothing it loads can be
  written by the command's commit, and it never saves.
- **Only input that may be briefly stale.** The read model lags its source. A value read from it may
  decide *how* the aggregate records something, never *whether* a rule across aggregates holds. An
  invariant that spans two aggregates is not enforced this way; it needs one aggregate, or a policy
  ([0028](0028-domain-event-policies-turn-an-event-into-commands.md)) that reacts after the fact.
- **A missing row is a decision.** The read model may not have the row yet, or no longer. The handler
  decides explicitly whether that is a failure or a default, rather than letting a `null` through.
- **A retry may read a newer value.** The command is not replayed from a recorded input. Where the
  value has to stay what it was when the command was decided, the caller passes it in the command.
- **The interface is narrow and named for what the handler needs**, like a query handler's store: one
  method returning one value, not a view built for a screen.

No analyzer rule enforces these limits. Whether a value may be stale is a property of the domain,
not of a type, so nothing at compile time can tell an acceptable read from one that hides an
invariant.

## Consequences

- A handler that needs another aggregate's value stays within one aggregate and one transaction,
  and its dependency is visible in its constructor and replaceable by a fake in a test.
- The decision depends on a value that may be out of date. Where that is wrong, the read is the
  wrong tool, and the review has to catch it; no rule does.
- The read model gains a second kind of reader. Changing its shape now touches command handlers as
  well as query handlers, which is one reason to keep the interface to the one value needed.
- On EF Core, the read model and the aggregate may share a `DbContext` in the command's scope. A read
  that tracks what it loads would let the command's commit write it; the implementation must not
  track.

## Alternatives considered

**Sending a query through `ISender`.** Rejected. The sender resolves from the command's own scope,
so a query sent from a handler runs a second pipeline on the same `DbContext` or `IDocumentSession`,
and the handler's constructor says only that it may send anything. Worse, the same `ISender` sends
commands too: a command sent from inside a handler runs its own `UnitOfWorkBehavior` in the same
scope, and its commit writes the outer command's changes early — the bypass 0018 closed for the raw
session, reopened through the dispatcher.

**Passing the value in the command.** Accepted where it fits, and preferred when the caller already
has the value or the value must not change between a decision and a retry. It does not fit when the
caller is a policy or a client that cannot know the value, and it moves trust to the caller: a value
the aggregate depends on is only as correct as whoever sent it.

**Copying the value into the aggregate.** A policy reacts to the source aggregate's event and sends a
command that stores the value in the dependent aggregate. Accepted where the dependent aggregate
needs the value for an invariant of its own, at the cost of a second copy and of the policy that
keeps it current. For an input that may be briefly stale, it is a second read model kept inside an
aggregate.

**Loading the other aggregate through its repository.** Rejected: `THSS0007` refuses two repository
types in one handler, and even a read-only load would invite a change to it in the same command.

**An analyzer rule that refuses `ISender` in a command handler.** Not part of this record. It would
make the alternative above impossible rather than discouraged, and is a decision of its own.
