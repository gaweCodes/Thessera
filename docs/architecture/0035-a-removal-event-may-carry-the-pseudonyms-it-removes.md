# 0035 — A removal event may carry the pseudonyms it removes

- **Status:** Accepted
- **Date:** 2026-12-05

## Context

[0032](0032-a-findable-identity-is-keyed-by-a-versioned-hmac-pseudonym.md) keys an identity that
must stay findable by a pseudonym, and says the pseudonym is still personal data, erased with what
it identifies through `RemoveAsync`. It does not say how that removal finds the pseudonyms.

A subject usually owns them across aggregates: a patient and its logins, each login keyed by its
pseudonym. One command writes one aggregate, so erasing the patient reaches the logins through a
domain-event policy ([0028](0028-domain-event-policies-turn-an-event-into-commands.md)), and the
policy learns which logins to remove from the patient's removal event
([0027](0027-an-aggregate-is-removed-through-its-repository.md)). That event is raised after the
patient's key is gone ([0031](0031-personal-data-in-events-is-crypto-shredded.md)), so nothing in it
can be encrypted with that key; and it is what re-removes the logins when an erasure is re-applied
to a restored backup. The pseudonyms therefore travel in it unencrypted. VitalSync, adopting the
CryptoShredding example, asked for this to be named rather than left implicit (issue #41).

## Decision

A removal event may list, unencrypted, the pseudonyms of the mappings that its subject's removal
has to reach. It is an accepted exception to "erased with what it identifies", bounded as follows:

- **Pseudonyms only.** Beside the subject's id, the event carries the pseudonyms and nothing else
  about the subject — never the identity they were computed from.
- **Bounded by the secret.** A pseudonym is tied back to an identity only by recomputing it from a
  guessed identity under its secret, and the purpose keeps it from being joined with pseudonyms of
  other uses. The secret is kept apart from the data and its backups; once a secret is replaced
  and its last copy destroyed, nobody can tie its pseudonyms to an identity any more.
- **Bounded in time.** On the event store the event is not appended: removal tombstones the stream
  and appends nothing. It rests in the message storage until its policies and integration-event
  mappers have handled it, in a dead letter until that expires
  ([0029](0029-dead-letters-expire.md)), and in backups of either until the backup retention
  expires — which the tombstone retention already has to cover. The earlier events that listed the
  pseudonyms on the subject are gone with its stream and live on in backups under the same bound.

Thessera adds no type for it. Which event announces the removal, and what it lists, stays the
domain's to say; the CryptoShredding example's `PatientErased` is the reference.

## Consequences

- A restored backup is cleaned up completely: re-applying the erasure removes the subject again,
  and its removal event lists the pseudonyms the restored stream held, so the policy removes the
  mappings as well.
- The pseudonyms outlive the mappings they keyed, for as long as the message storage, its dead
  letters and the backups keep them. That period belongs in the records of processing, beside the
  key store's.
- Without its secret, a pseudonym reveals nothing; with it, a guessed identity can be confirmed. A
  leaked secret therefore also exposes the pseudonyms in removal events and backups, and is replaced
  as 0032 describes.
- The event lists only the mappings the subject knew of when it was erased. A mapping added after
  the event was raised, or whose policy had not reached the subject yet, is not reached by it.

## Alternatives considered

**Encrypting the pseudonyms with the subject's key.** The key is deleted before the event is
raised, and on a re-applied erasure it is long gone; nothing could read them.

**Finding the mappings through a read model of the subject's pseudonyms.** Keeps them out of the
event, but the read model holds the same pseudonyms in plaintext, in its own store and backups, and
it lags: a mapping it has not projected yet is missed just the same.

**Removing the mappings in the same command as the subject.** Would write several aggregates in one
command, against the rule 0028 is built on, and a mapping on another store or in another service
cannot join that transaction anyway.

**Encrypting the pseudonyms with a key of their own.** A key that outlives the subject decrypts
them as long as it lives, so it bounds nothing the secret does not already bound, and it adds a
key to keep, back up and delete.
