# 0048 — A held-back projection that cannot be applied is dead-lettered

- **Status:** Accepted
- **Date:** 2026-12-10

## Context

[0046](0046-a-read-model-is-rebuilt-into-a-shadow-while-its-projections-are-parked.md) parks an
aggregate's projections while its read model is rebuilt and applies them in order after the swap.
It accepted that a parked projection which fails stops the drain: the marker stays, the projections
stay parked, and the recovery retries after the lease runs out. For a transient fault that is the
right answer. For a projection that fails on every attempt — a handler bug, an event its handler
cannot read — it is not: the recovery retries forever, the aggregate's later projections queue up
behind it, and every read model of that aggregate stays stale until someone fixes the code.

A projection delivered outside a rebuild does not behave like that. Thessera's messaging policies
retry an unclassified failure a few times, and Wolverine then moves the message to its dead-letter
storage, where the dead-letter health check reports it as *degraded* and an operator can replay it. A projection that
happens to arrive during a rebuild was treated more harshly than the same projection a minute later.

## Decision

The drain dead-letters a parked projection that cannot succeed on a retry and goes on with the rest.

- `IProjectionDeadLetterChannel` in `GaWeCodes.Thessera.Core` is the seam that takes a projection the
  drain gives up on, together with the exception. The Wolverine runtime registers one that routes
  the projection like a live one and moves it to Wolverine's dead-letter storage under the event's
  id, so it shows up where a dead-lettered live projection does and can be replayed the same way;
  storing it twice under that id is a no-op.
- The drain classifies a failure the way the live path does. A cancellation of the run, a
  `TimeoutException` and a fault the store reports as transient are rethrown, and the recovery
  retries them after the lease runs out, as before. Any other failure is handed to the channel, the
  drain logs it as an error and deletes the parked projection, and the next one is applied.
- A host without a channel keeps the behaviour of 0046: the failure stops the drain.

The decision rests on Hohpe and Woolf, *Enterprise Integration Patterns*: a message the receiver
cannot process is moved aside onto a channel of its own ("Invalid Message Channel"; the dead-letter
storage Wolverine keeps plays that role, under the name of the "Dead Letter Channel") instead of
blocking the channel it arrived on. It also follows Nygard's "Bulkheads" in *Release It!*: one
failing projection must not take the aggregate's other projections down with it.

It deliberately departs from the live path in one respect. The live path retries an unclassified
failure a few times in process before it gives up; the drain gives up at once. The drain applies
the parked projections of one aggregate in order, so an in-process wait would hold every later one
back for the length of the back-off, and a failure the store does not classify as transient has
not been observed to clear by itself. A retry after the fix is still possible, by replaying the
dead letter.

## Consequences

- A poison projection no longer keeps an aggregate's read models stale: the drain completes, the
  marker is removed, and the read model reflects every other change.
- The read model misses the dead-lettered change until it is replayed or the read model is rebuilt
  again — the same state a dead-lettered live projection leaves, and reported by the same health
  check.
- A replayed dead letter runs through the live path. It is parked again if a rebuild runs, and
  ignored if the read model already holds a newer version, because projections are idempotent by
  `Version`.
- A failure that is transient but not recognised as such is dead-lettered instead of retried; the
  remedy is to replay it.
- A host that uses the Core rebuild without Wolverine keeps the blocking drain unless it registers a
  channel of its own.

## Alternatives considered

- **Retry in process, as the live path does, then dead-letter.** Rejected for the reason above: the
  back-off holds every later projection of the aggregate, and the recovery already retries what is
  transient, durably and across instances.
- **Skip the failed projection and only log it.** Rejected: the change would be lost without a trace
  an operator can act on, which is what a dead-letter channel exists to prevent.
- **Count attempts on the parked row and give up after a limit.** Rejected: it needs a schema change
  in every gate, and it still blocks the aggregate for the whole series of lease expiries.
