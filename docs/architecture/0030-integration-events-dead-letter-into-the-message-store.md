# 0030 — Integration events dead-letter into the message store, not the broker

- **Status:** Accepted
- **Date:** 2026-12-02

## Context

[0029](0029-dead-letters-expire.md) bounds dead letters by time: Wolverine's dead-letter table
expires its rows, and the `thessera-dead-letters` health check counts them. Both reach only that
table.

A subscriber queue declared by `SubscribeToIntegrationEvents` did not dead-letter into it. Wolverine's
RabbitMQ transport defaults to the broker's native dead lettering: the queue is declared with an
`x-dead-letter-exchange` argument, and an integration event its consumer fails to handle for good is
rejected into the shared `wolverine-dead-letter-queue` on the broker. There it is kept forever,
outside the expiry and invisible to the health check — the very gap 0029 set out to close, reopened
for every message that crosses a context boundary.

## Decision

A subscriber queue dead-letters into Wolverine's message storage. `ConfigureSubscription` sets the
listener's dead-letter queueing to `DeadLetterQueueMode.WolverineStorage`, so the queue is declared
without `x-dead-letter-exchange` and a message that fails for good is written to
`wolverine_dead_letters`, in the database of the service that consumed it. The retention of 0029
and the dead-letter health check apply to it as to any other dead letter.

The setting is per listener, not transport-wide: Thessera declares the subscriber queues, so it
decides their dead lettering, and leaves any queue a host declares itself to the host.

A queue that an earlier version declared for native dead lettering is not migrated. RabbitMQ refuses
to redeclare a queue with different arguments, so a host started against such a queue stops at
startup, with Wolverine's message naming the queue and the `x-dead-letter-exchange` argument it
objected to. The upgrade is to let each subscriber queue drain, delete it, and let the next start
declare it again.

## Consequences

- Every dead letter a Thessera host produces sits in one place, its own database, expires there and
  is counted there.
- A dead letter belongs to the service whose consumer failed, not to a broker queue every service
  shares.
- Upgrading from `1.0.0-rc.1` is a breaking step for any host that subscribes: each subscriber queue
  has to be drained and deleted once, and messages left in the old `wolverine-dead-letter-queue`
  have to be dealt with by hand. Thessera is still before 1.0, which is when such a step is cheapest.
- Dead letters can no longer be inspected or moved with the broker's own tools; they are replayed
  or discarded through Wolverine's dead-letter storage, like the ones the local queues produce.
- Nothing in the public surface changes.

## Alternatives considered

**Keeping native dead lettering and turning on `EnableDeadLetterQueueRecovery`.** Rejected: it
would avoid the upgrade step, but every service would consume the one shared
`wolverine-dead-letter-queue` and copy whatever it found into its own database — one service's
failures into another's storage, health check and retention.

**Deleting and redeclaring an old queue at startup.** Rejected: it would drop whatever the queue
still holds, silently, on a path that runs on every start.

**Leaving the gap and documenting it.** Rejected: it keeps exactly the unbounded store of payloads
0029 decided against, for the messages that travel furthest.
