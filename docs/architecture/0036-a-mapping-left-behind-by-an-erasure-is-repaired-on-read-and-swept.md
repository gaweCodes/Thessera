# 0036 — A mapping left behind by an erasure is repaired on read and swept

- **Status:** Accepted
- **Date:** 2026-12-05

## Context

[0035](0035-a-removal-event-may-carry-the-pseudonyms-it-removes.md) lets the event that announces a
subject's erasure list the pseudonyms of its mappings, so a policy removes them. It reaches only
the mappings the subject knew of: one linked in the moment the subject is erased, or whose policy
had not listed it on the subject yet, stays behind. In the CryptoShredding example that is a
`Login` whose patient no longer exists. It holds a pseudonym — personal data — for a subject that
is gone, so keeping it breaks storage limitation (GDPR Art. 5(1)(e)), and signing in with it names
a patient that cannot be loaded. VitalSync, adopting the example, raised this in issue #41.

The gap is a race between two aggregates. Closing it inside one transaction would write both, which
[0028](0028-domain-event-policies-turn-an-event-into-commands.md) rules out; closing it with a
pending state that every link has to confirm against the subject is a saga, with its own state,
timeouts and compensation, for a window measured in milliseconds.

## Decision

A mapping left behind is not prevented; it is detected and removed, the way replicated stores repair
divergent replicas — on read, and by a periodic sweep.

- **The check is "does the subject still have a key".** The Gdpr package offers
  `IDataSubjectKeyCheck`, on owning and read-only hosts alike. A subject erased through crypto-
  shredding has no key; a subject that never had one answers the same. The check asks the key store
  on every call and bypasses the key cache, so an erasure is seen at once, on every instance.
- **Repair on read.** The command that resolves a mapping checks its subject first. If the key is
  gone, it removes the mapping and succeeds with "no subject", so its unit of work commits the
  removal; the caller sees the same as for a mapping that never existed.
- **Sweep.** A periodic job enumerates the mappings and sends one command per mapping that does the
  same check and removal. The job is not a handler, so it may dispatch
  ([0034](0034-an-analyzer-rule-refuses-a-command-handler-a-way-to-dispatch.md)); each command writes
  only its one aggregate. Its interval bounds how long a mapping that is never read again outlives
  its subject, and belongs in the records of processing.

Thessera adds no sweep type. Which aggregates are mappings, how they are enumerated and how often
the sweep runs is the domain's to say; the CryptoShredding example's `OrphanedLoginSweep` is the
reference.

## Consequences

- The policy of 0035 stays the main path; repair and sweep only close what it misses. Both are
  idempotent, so running them together with the policy is safe — at worst one of two removals of
  the same mapping fails on optimistic concurrency and is retried or found already gone.
- A mapping left behind lives until it is next read or the next sweep, whichever comes first.
- A subject that never had a key reads as erased. A mapping may therefore only point at a subject
  whose key is created no later than the mapping is linked; in the example the key is created when
  the patient is registered.
- The check is a key-store read per call, without the cache. That is cheap for a sign-in and for a
  sweep that runs rarely, but it is not meant for a hot loop.

## Alternatives considered

**A saga that links a mapping only after the subject confirms it.** Closes the window, but every
link becomes a pending state with timeouts and compensation, for a race that is rare and harmless
once repaired.

**Checking the subject's aggregate or a read model instead of the key.** Loading the aggregate reads
a second aggregate in the command, and a read model lags the erasure it should detect. The key is
what the erasure deletes first, and the key store is the one place every instance sees it at once.

**Keeping a tombstone per mapping, or refusing a link to an erased subject.** A link checked at the
moment it is written can still lose the race against an erasure committed a moment later; only a
check after both are written closes it.

**Using the cached key lookup.** Cheaper, but another instance may keep a forgotten key for up to the
cache's minute, and the repair would miss the erasure it exists for.
