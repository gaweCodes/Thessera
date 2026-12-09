# 0040 — A domain event carries the personal data its state needs, marked

- **Status:** Accepted
- **Date:** 2026-12-07

## Context

The Domain and Application READMEs, and [0029](0029-dead-letters-expire.md) after them, give one
piece of guidance: a domain event carries identities, not personal data — name a person by their key
and leave their name, address or measurements in the aggregate, so that nothing personal travels
through a queue. That is Fowler's *Event Notification*, an event that carries little more than an
id ("What do you mean by 'Event-Driven'?", 2017). [0031](0031-personal-data-in-events-is-crypto-shredded.md) kept that guidance as
the default and took up crypto-shredding only for the case it named as unreachable: an
event-sourced aggregate whose state is personal.

The guidance cannot be followed by any aggregate whose state holds personal data, on either store.
The state of an aggregate changes only by applying an event it raised — `RaiseEvent` hands the
event to `Apply`, and there is no other way to set it, the fold at the heart of event sourcing
(Fowler, "Event Sourcing", 2005). A name that is to be in the aggregate is
first in the event that puts it there, and with that event in the outbox, the inbox and dead-letter
storage. A state-stored aggregate is no different from an event-sourced one here: its columns are
the result of the same `Apply`. [0038](0038-personal-data-in-state-columns-is-crypto-shredded.md)
encrypts those columns, and the events that fill them were already covered by 0031.

A read model meets the same limit. An `IProjectionHandler<TDomainEvent>` receives the event and its
metadata, nothing else, so a read model that shows a personal value gets it from the event or not
at all.

VitalSync's People context made the gap concrete: it keeps a person's profile picture, reduced to a
thumbnail, on a state-stored aggregate and shows it from a read model. Under the guidance the bytes
could reach neither.

## Decision

A domain event carries the data its aggregate's state and its projections need, personal data
included — Fowler's *Event-Carried State Transfer* (2017), whose cost, as he names it, is that the
data is copied to every receiver.
Every personal property of an event is marked `[PersonalData]`, so that with
`GaWeCodes.Thessera.Gdpr` wired each copy — in the event stream, in a state column, in the outbox,
the inbox and dead-letter storage, in another service, and in every backup that does not also hold
the key — becomes unreadable once its subject is erased. That is *Crypto-Shredding* (Verraes,
"Eventsourcing Patterns: Crypto-Shredding", 2019): one key per subject, and deleting the key makes
every copy unusable.

- **Identities only, where nothing personal changes.** An event whose state change is not personal
  names the person by their key and carries nothing more. That includes the event an aggregate
  raises to announce its removal ([0027](0027-an-aggregate-is-removed-through-its-repository.md)),
  which carries its identity and, under
  [0035](0035-a-removal-event-may-carry-the-pseudonyms-it-removes.md), the pseudonyms it removes.
- **The Gdpr package is for every aggregate whose state is personal.** It is no longer limited to
  event-sourced aggregates. It stays a package of its own, and a host whose aggregates hold no
  personal data does not reference it.
- **Large binaries stay outside.** As [0039](0039-an-erased-data-subject-is-an-expected-failure.md)
  says, a marked binary grows by about 1.8 times; an event carries a thumbnail, not a photo or a
  document.
- **Erasure is unchanged.** 0027's physical deletion through `RemoveAsync` remains how an aggregate
  is erased, and 0029 and [0030](0030-integration-events-dead-letter-into-the-message-store.md)
  remain the bound for everything nobody marked.

This record supersedes the guidance in 0029 and the limit of 0031 to event-sourced aggregates.
Neither the expiry of 0029 nor the mechanism of 0031 changes.

## Consequences

- The Domain and Application READMEs tell a consumer to mark a personal property of an event
  instead of keeping it out, and the Gdpr README names every aggregate whose state is personal as
  the case it is for.
- A host that keeps personal data in an aggregate without the Gdpr package holds it in plaintext in
  its message storage until retention runs out, and in its backups for their lifetime. The old
  guidance promised otherwise but could not keep that promise; this record says so.
- Every marked field is encrypted on each write and decrypted on each read, and grows when it is
  stored.
- Thessera cannot tell a personal property from any other. Marking it stays the domain's
  responsibility, as it was under 0031.
- Whether deleting a key counts as erasing the data under the GDPR is a legal question that Verraes
  leaves open, and this record does not answer it either. It makes every copy unreadable; it does
  not make the ciphertext disappear.
- Nothing in the public surface changes.

## Alternatives considered

**Keeping the guidance and naming the exceptions.** Rejected: the exception is every aggregate
whose state holds personal data, which is exactly the case the guidance is about. A rule that does
not hold where it matters misleads more than it guides.

**A way to change state without an event, or a projection that reads the stored state.** Rejected:
the single path through `Apply` is what lets one domain model run state-stored or event-stored as a
matter of wiring. A second path would hold only for the state store, and an event-sourced aggregate
would still need the data in its events.

**Keeping personal data outside, behind a reference, in every case** — Verraes's *Forgettable
Payloads* (2019). Rejected as the general answer: it is right for a large binary, as 0039 says, but
for a name or a date of birth it adds a second store, its own erasure and a lookup on every read,
for data that crypto-shredding already covers.
