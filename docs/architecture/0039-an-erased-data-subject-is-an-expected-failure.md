# 0039 — An erased data subject is an expected failure, and its contracts live in Application

- **Status:** Accepted
- **Date:** 2026-12-07

## Context

Since [0031](0031-personal-data-in-events-is-crypto-shredded.md) and
[0038](0038-personal-data-in-state-columns-is-crypto-shredded.md), writing personal data for an
erased subject throws `DataSubjectErasedException`, because the key store refuses to create a new key
under a tombstone. Three consequences of that showed up once the erasure examples ran against it:

- **The contracts sat in the wrong layer.** `IDataSubjectEraser`, `IDataSubjectKeyCheck` and
  `DataSubjectErasedException` lived in `GaWeCodes.Thessera.Gdpr`, beside the cryptography that
  implements them. A command handler that erases a subject or asks whether it still has a key — an
  application concern — had to reference the infrastructure package to do so. `IPseudonymizer`, the
  other contract a handler needs, already lived in `GaWeCodes.Thessera.Application.Privacy`.
- **An erased subject surfaced as an unexpected exception.** The exception escapes the dispatcher,
  so the caller sees a crash rather than a `Result`, and the logs report a fault for what is a
  legitimate outcome: the subject is gone and the write cannot happen.
- **A policy retried what could never succeed.** Under [0028](0028-domain-event-policies-turn-an-event-into-commands.md)
  a policy message fails when any of its commands fails, so a command that hits an erased subject —
  typical when an erasure races a reaction to an earlier event — was retried until it reached the
  error queue, raising the dead-letter health check for nothing.

Two gaps came with it: inserting a *new* state-stored aggregate for an erased subject was not
covered, and a marked `byte[]` property changed in place, without assigning a new array, was not
detected, because the snapshot taken at load held the same array instance.

## Decision

An erased data subject is an **expected failure**, and the contracts that name it belong to the
application layer.

- **`IDataSubjectEraser`, `IDataSubjectKeyCheck` and `DataSubjectErasedException` move to
  `GaWeCodes.Thessera.Application.Privacy`.** Their implementations stay in
  `GaWeCodes.Thessera.Gdpr`. The move changes their namespace and assembly, so it is a breaking change
  and ships as 2.0.0. This is Evans's layering — the application layer coordinates, the
  infrastructure layer supplies technical capabilities (*Domain-Driven Design*, 2003, chapter 4) —
  and Fowler's *Separated Interface*: the interface lives with the code that uses it, the
  implementation in a package that code need not reference (*Patterns of Enterprise Application
  Architecture*, 2002, chapter 18).
- **`ExceptionToResultBehavior` translates the exception** into `Failure.NotFound` with the code
  `gdpr.data_subject_erased`, carried as `DataSubjectErasedException.FailureCode`. It finds the
  exception also when a store wraps it, through the `InnerException` chain and the inner exceptions
  of an `AggregateException`. `NotFound` fits because what the command needs — the subject — no
  longer exists; the own code lets a caller tell it from an ordinary missing aggregate. The
  failure's message is a fixed text that names no subject, because a failure often reaches a
  client, and a pseudonymous id is still personal data (GDPR, recital 26). An outcome the caller
  has to handle belongs in the return value, not in an exception (Bloch, *Effective Java*, 3rd ed.,
  2018, item 69; Cwalina, Abrams, *Framework Design Guidelines*, the chapter on exceptions). Thessera departs from
  that in where the exception starts: the key store refuses the key below serialization, which
  cannot return a `Result`, so it throws there and the dispatcher's boundary translates.
- **`PolicyRunner` does not count that failure.** A command whose failures all carry the code is
  treated as done; any other failure of the message still fails it, exactly as 0028 decided. A
  fault that is not transient is not retried but ends the operation — the *Cancel* strategy of the
  Retry pattern (Microsoft, Azure Architecture Center, "Retry pattern").
- **A new state-stored aggregate of an erased subject** is refused like a changed column: its
  first write asks for a key, and the key store refuses it.
- **Binary personal data is supported.** In an event or a message, a marked `ReadOnlyMemory<byte>`
  carries it without an array property. In a state column it is a `byte[]`: the snapshot copies the
  array — a defensive copy, because an array is mutable (Bloch, *Effective Java*, 3rd ed., 2018,
  item 50) — and a change is detected by comparing content, so a change made inside the array is
  encrypted at commit. That public array property hits `CA1819`, which is suppressed on the property
  with a `Justification` — in the tests on `CustomerState.Photo` — because the package finds
  personal data through public properties only.

## Consequences

- An application layer erases subjects and checks keys without referencing the Gdpr package.
  Existing code changes its `using` from `GaWeCodes.Thessera.Gdpr` to
  `GaWeCodes.Thessera.Application.Privacy`; nothing else about the types changed.
- A caller receives a failed `Result` instead of an exception. Code that caught
  `DataSubjectErasedException` around a dispatched command no longer sees it and has to check the
  failure code instead. The exception still escapes where no dispatcher runs: serializing an
  outgoing message, and `EraseDataSubjectHandler`, which keeps failing on a failed erase command.
- The failure names no subject, so a caller who needs to know which one has to take it from its
  own command. The exception's message, which names the subject's pseudonymous id, appears where
  the exception still escapes.
- A policy command that met an erased subject leaves no trace in the error queue. A command that
  fails for any other reason in the same message still fails it, and the retry sends the erased
  one again — idempotent, as 0028 already requires.
- A binary field grows by about 1.8 times, because it is Base64 inside JSON and its ciphertext is
  Base64 again. Large binaries belong outside, with only a reference marked — the *Claim Check*
  (Hohpe, Woolf, *Enterprise Integration Patterns*, 2003), or for personal data Verraes's
  *Forgettable Payloads* ("Eventsourcing Patterns: Forgettable Payloads", 2019).
- Every consumer that marks a `byte[]` state property meets `CA1819` and suppresses it on that
  property.

## Alternatives considered

**Type forwarders instead of a major version.** Rejected: a forwarder bridges a move between
assemblies, not a change of namespace, so source would break regardless — and a change that breaks
the public API raises the major version (Semantic Versioning 2.0.0, item 8).

**A new `FailureCategory` for an erased subject.** Rejected: `FailureCategory` may grow in a minor
version, but every caller would then need to learn it, while `NotFound` already describes the
outcome and the code distinguishes it.

**Letting the policy treat every `NotFound` as done.** Rejected: an ordinary missing aggregate may be
a bug or a race worth retrying; only the erased subject is known never to come back.

**Storing a `byte[]` in a binary column.** Rejected: the encrypted field is a JSON object with its
key version and subject, the same as in an event; a second, binary format would double the code
that reads and writes it for a gain that matters only for large binaries, which belong outside.

**Relaxing `CA1819` for every test, or solution-wide.** Rejected by
[0026](0026-a-relaxed-rule-is-scoped-to-its-cause.md): the reason holds for the marked array
property, not for the scope.
