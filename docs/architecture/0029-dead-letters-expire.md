# 0029 — Dead letters expire, by default after 30 days

- **Status:** Superseded by [0040](0040-a-domain-event-carries-the-personal-data-its-state-needs.md)
  for what a domain event carries; the expiry is unchanged.
- **Date:** 2026-12-02

## Context

Erasing an aggregate ([0027](0027-an-aggregate-is-removed-through-its-repository.md)) removes it
from its store, but copies of what it raised rest elsewhere, serialized into Wolverine's message
storage:

- **The outbox** holds an envelope until it is sent, and is empty again shortly after the commit.
- **The inbox** keeps handled messages for the idempotency window, `KeepAfterMessageHandling`, which
  Thessera fixes at seven days.
- **Dead-letter storage** keeps a message that failed for good, and today keeps it forever:
  Wolverine's dead-letter expiry is off unless a host turns it on.

The first two are bounded; the third is not. A dead-lettered `DomainEventEnvelope` or
`ProjectionEnvelope` carries the full payload of its event, so any personal data in that event
stays in the database for as long as nobody replays or deletes the message.

Thessera cannot find and delete those copies selectively. A payload is JSON it wrote but does not
interpret; which property is personal is the domain's knowledge, not the framework's.

## Decision

Thessera turns dead-letter expiry on. With a store selected, the Wolverine runtime sets
`DurabilitySettings.DeadLetterQueueExpirationEnabled` and gives `DeadLetterQueueExpiration` a
default of **30 days**, next to where it already sets the idempotency window.

The retention is configurable through the existing `CustomizeWolverine` seam rather than through a
new option: a host sets `options.Durability.DeadLetterQueueExpiration` to a value of its own, or
turns expiry off again. `WolverineRuntimeActivator` runs customizations last so that a host can
override the family's defaults; a test pins that the host's value wins over Thessera's for this
setting.

The inbox and the outbox stay as they are. The idempotency window remains seven days, because it is
what makes redelivery safe; the outbox needs no retention of its own.

What Thessera can bound, it bounds by time. What it cannot see, it leaves to guidance, written into
the package READMEs: **a domain event carries identities, not personal data.** An event that names
a person by their key and leaves their name, address or measurements in the aggregate puts nothing
personal into a queue in the first place.

## Consequences

- Personal data that reached dead-letter storage is gone after the retention at the latest, without
  anybody having to find it. Thirty days gives an operator time to notice a degraded health check
  and replay a message before it expires.
- A dead letter that nobody replays within the retention is lost, and with it the work it carried.
  For an erasure step decided by a policy
  ([0028](0028-domain-event-policies-turn-an-event-into-commands.md)) that means a dependent
  aggregate stays behind. The mitigations are the dead-letter health check, which reports degraded
  while a dead letter waits, and the consumer's own list of erased identities, from which the
  erasure can be sent again.
- Expiry applies to messages dead-lettered after it was turned on. Dead letters already stored when
  a host upgrades keep no expiry and have to be cleaned up once by hand.
- A host that needs dead letters for longer — for an audit, or because nobody watches the health
  check — has to say so, and in doing so takes on the retention of whatever personal data they
  hold.
- The seven-day inbox remains a window during which a handled message, payload included, still
  exists. Payloads that carry identities only keep that window harmless.
- Nothing in the public surface changes.

## Alternatives considered

**Leaving expiry off, and documenting it.** Rejected: an unbounded store of payloads is the default
nobody chooses on purpose, and a host that never reads the documentation keeps personal data
forever.

**Deleting the dead letters of an erased aggregate.** Rejected: dead-letter storage is indexed by
message, not by aggregate, and finding the rows that mention one would mean parsing every payload —
for a single key that is not even always where personal data is.

**A dedicated Thessera option, such as `UseDeadLetterRetention(TimeSpan)`.** Not chosen: it would be
a second name for a Wolverine setting that a host can already reach, and new public surface for
every runtime to honour. It remains possible if a second runtime ever needs the same knob.

**Shortening the idempotency window.** Rejected: it would shrink the inbox's copy of a payload, but
at the price of the protection against duplicate delivery the window exists for.

**Encrypting payloads at rest.** Rejected for the same reasons crypto-shredding was in
[0027](0027-an-aggregate-is-removed-through-its-repository.md): it does not remove anything, and it
makes every reader of a message depend on key management.
