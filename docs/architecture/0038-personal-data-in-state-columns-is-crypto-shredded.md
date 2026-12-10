# 0038 — Personal data in a state-stored aggregate's columns is crypto-shredded

- **Status:** Accepted
- **Date:** 2026-12-06

## Context

[0031](0031-personal-data-in-events-is-crypto-shredded.md) encrypts `[PersonalData]` fields where
Thessera's JSON serialization persists them — the Marten event store and Wolverine's message
storage — and deferred the EF Core columns of a state-stored aggregate to a later cut. Until then a
marked property of such an aggregate is stored in plaintext, and its erasure is the physical
deletion of [0027](0027-an-aggregate-is-removed-through-its-repository.md) only (issue #37).

That leaves the row readable in every backup of the state store for the backup's lifetime. The
tombstones of 0031 remove a restored row again at the next start, but the backup itself never
becomes unreadable. The domain events such an aggregate raises are already covered, because their
envelopes go through Wolverine's message storage. VitalSync's People context is the concrete case:
it keeps a person's date of birth on a state-stored aggregate.

Four constraints shape the answer:

- **A column is found by, a ciphertext is not.** With one key per subject and randomized
  encryption, an encrypted column is useless for `WHERE`, `ORDER BY`, a unique index or a join.
  Deterministic encryption keeps equality but leaks it — frequency analysis recovers the values of
  low-entropy columns (Naveed, Kamara and Wright, CCS 2015) — and still allows no range query. SQL
  Server's Always Encrypted draws the same line between its deterministic and randomized modes.
- **A value converter sees one value.** EF Core's value converters can neither read another
  property of the entity nor reach the current `DbContext` (efcore#13947, efcore#12205), and the
  model they live in is cached across contexts. A converter cannot know whose key encrypts a value.
- **The removal has to load the row.** 0027 removes an aggregate by loading it, letting it raise its
  removal event and calling `RemoveAsync`. A row that cannot be loaded once its key is gone could
  never be removed — not by the erasure command, and not by its re-application after a restore.
- **The Gdpr package depends on no store.** It reaches the event store through
  `IJsonSerializationContributor`, a seam of Core that the Marten adapter applies. Marten-only
  consumers do not pull in EF Core, and EF Core-only consumers do not pull in Marten.

## Decision

A `[PersonalData]` property of a state-stored aggregate is stored as the same encrypted field 0031
writes into events, keyed by the data subject the aggregate state declares. Core carries the seam,
`GaWeCodes.Thessera.Persistence.EfCore` maps and applies it, and `GaWeCodes.Thessera.Gdpr`
implements it — the Gdpr package references EF Core no more than it references Marten.

- **The seam.** Core gains `IPersonalDataProtector`, beside `IJsonSerializationContributor`. Its
  `Protect` turns a marked property's value into an encrypted field under the key of a given
  aggregate state's data subject; its `Unprotect` turns a stored field back into a value of the
  property, or into its fallback when the key is gone. Its `IsProtected` answers whether a stored text
  is already an encrypted field under the given subject, and its `TryReseal` encrypts a value that is
  already stored — see "Plaintext written before". `UseGdpr` and `UseGdprReadOnly` register it.
- **The data subject.** The aggregate state declares it with `[DataSubject]`, under the same rule as
  an event: exactly one, of a type that has a declared id format, never itself personal. When the
  aggregate's own identity is the subject, the state marks its `Id` override
  (`[DataSubject] public override PersonId Id { get; init; }`). The subject is never inferred from
  the key, because the data of one aggregate often belongs to someone else — an appointment's to its
  patient.
- **A part inherits its subject.** An owned type of the state — a reference or a collection, in the
  root's table or in its own — may carry marked properties too. It is encrypted under its own
  `[DataSubject]` where it declares one, and otherwise under the subject of the nearest type holding
  it that declares one, up to the root state; a part's own marking overrides the inherited one, as a
  contact card that belongs to someone other than its book's owner. Gdpr's per-type check is strict
  only for types reachable from a domain or integration event, because only there does a value travel
  without the state that holds it. The host does not start when a marked property of a part finds no
  subject on its way to the root, or when the part is mapped to JSON. Complex types stay refused:
  EF Core gives them no shadow property, which the mapping below needs.
- **The mapping.** When the seam is registered, a model convention of `Persistence.EfCore` replaces
  each marked property by a shadow string property under the property's declared column name, so a
  configured column type or maximum length no longer applies. A constructor parameter of a marked
  property is bound to its default and the property is set after materialization. The
  convention needs no service, so the model stays cacheable. Without the Gdpr package wired, a
  marked property maps as before and is stored in plaintext, as 0031 states.
- **Writing.** The unit of work encrypts at commit, where the root state and therefore its subject
  are known, walking every part the state owns. It encrypts a value when it differs from what the
  row was loaded with, or when the stored text is not yet an encrypted field under the subject it
  belongs to; an unchanged, already encrypted field keeps its ciphertext and is not rewritten.
  Writing a changed value for a subject without a key throws `DataSubjectErasedException` on the
  owning service and `InvalidOperationException` on a receiving one, exactly as serialization does.
- **Plaintext written before.** A column marked after rows were written holds plaintext, which is
  read in the property's JSON form, the same rule 0031 applies to events written before the package
  was wired. Any commit of the aggregate encrypts every such column of it, not only a changed one —
  the "encrypt on write" migration the literature recommends. Rows no command touches are reached by
  `PersonalDataBackfillRunner<TContext>`, which the EF Core state store registers: it pages through
  every aggregate state with marked properties in batches, encrypts what is still plaintext and saves
  without raising the version, which still guards the write against a concurrent commit. It is
  idempotent and returns how many states it rewrote, so it can be repeated until that is zero. Where
  the subject was erased before its plaintext was ever encrypted, the owning service's `TryReseal`
  overwrites the value with an encrypted field under a key that is discarded at once, so the column
  reads as its fallback, the same as a column whose key was deleted. A receiving service cannot do
  that: its key store only lets it read, and a subject without a key may have been erased or may
  simply never have had one, as for data the owner held before it wired the package. Its `TryReseal`
  therefore declines, and the plaintext is left as it is — the commit or the backfill carries on
  with the other columns and rows. Destroying data on an ambiguous signal would itself be a breach
  of availability (GDPR Art. 4(12), Art. 32); the receiver's copy goes, as the regulation's Art. 19
  and the "forgettable payloads" pattern expect, when the owner's erasure event reaches it.
- **Reading.** A materialization interceptor that the adapter adds to the context options it builds
  decrypts each marked column into its property. The stored field names its subject, so reading
  needs no root.
- **A shredded column reads as its fallback.** Once the key is gone — between the key deletion and
  the row's removal, and after a restore until the tombstone is re-applied — a marked property
  holds the `Fallback` declared at its marking, or the default of its type, never an exception. The
  erasure command therefore loads the row, raises the removal event and removes it, as 0027 expects.
- **A marked column is never used to find a row.** The host does not start when a marked property
  is part of a primary, alternate or foreign key, of an index, is the concurrency token, or sits in
  a complex type. A LINQ query over a marked property fails at translation,
  because the property is no longer mapped. A column a lookup depends on stays plaintext and is
  keyed by a pseudonym ([0032](0032-a-findable-identity-is-keyed-by-a-versioned-hmac-pseudonym.md))
  where it identifies a person — the blind index the literature recommends for searchable
  encrypted data — and is erased by `RemoveAsync`.
- **The format.** The column holds the JSON of 0031's encrypted field as text: format version,
  algorithm, key version, subject, nonce and ciphertext, over the property's JSON form. One format
  serves events and rows, and it changes only by addition
  ([0021](0021-a-stored-domain-event-changes-only-by-addition.md)). `null` stays `NULL`.

## Consequences

- Deleting a subject's key shreds its marked columns in the state store and in every backup that
  does not also hold the key — the cryptographic erase of NIST SP 800-88, which holds only while
  the key store is backed up apart from the data, as 0031 already requires.
- Loading a state-stored aggregate with marked fields depends on the key store being reachable, as
  reading an event already does. Keys are cached as they are for serialization.
- A marked column can only be read back, never searched, sorted or constrained. A consumer that
  needs to find a row by personal data keeps a pseudonym column beside it and pays for that column
  with physical deletion instead of shredding.
- Marking a property of an existing table is a migration: its column becomes a string column. Its
  plaintext stays readable until the aggregate's next commit or a run of the backfill encrypts it;
  a deployment that marks existing data runs the backfill once after the migration.
- A commit or a backfill on the owning service that meets plaintext of an erased subject overwrites
  it rather than throwing, so the legacy value is gone from the live table even though no key ever
  covered it. Backups taken before that keep the plaintext; only their expiry removes it. On a
  receiving service the same plaintext stays until its own erasure removes the row; where an erasure
  event can be lost, a sweep over `IDataSubjectKeyCheck` that the receiver decides on removes it.
- A shredded row still loads, with fallbacks. A handler other than the erasure command that loads it
  sees plausible values, not an error; `IDataSubjectKeyCheck` answers whether the subject is gone.
- Read models stay outside this decision. A projection that copies a marked field into its own
  rows keeps plaintext until it handles the removal event, as 0031 states.
- A part without a `[DataSubject]` of its own is only safe inside its state. Serialized into a
  message on its own, its marked property finds no subject and throws at runtime; the start-up check
  catches this only where the type is reachable from an event. Complex types cannot carry marked
  properties.
- Core gains a public interface, and `Persistence.EfCore` gains a convention and an interceptor in
  the context options it builds, and a public backfill runner. Each marked column costs a key lookup and a cipher operation per
  load, and per changed write; types without marked properties pay nothing.
- Anything that reads the table outside EF Core — raw SQL, reporting, exports — sees ciphertext.

## Alternatives considered

**A value converter.** The documented way to encrypt a column in EF Core, and the first thing a
consumer would try. Rejected: a converter sees one value, cannot read the subject from another
property and cannot reach the key store through the context, and every row would need the same key.

**Inferring the subject from the aggregate key.** Needs no attribute where the aggregate is the
person, but silently encrypts with the wrong key wherever the data belongs to someone else. One
explicit attribute on the `Id` override costs nothing.

**Deterministic encryption, to keep the column searchable.** Leaks equality and frequencies, still
allows no range query, and a deterministic ciphertext keyed per subject would not even match across
subjects. A keyed pseudonym in a separate column gives the lookup without exposing the value.

**Encryption in the database** — transparent data encryption or `pgcrypto`. TDE protects files at
rest under one key per database, so it can neither shred one subject nor protect a logical backup.
`pgcrypto` puts keys into SQL statements and logs and ties the format to one database.

**Encrypting the whole state as one document.** Shreds everything with one field, but turns the
state store into a document store: no unmarked column could be queried either.

**Throwing when a shredded column is read.** Makes an erased subject impossible to overlook, but the
erasure command could no longer load the row it has to remove, and a restored row would never go
away. It is the same reason 0031 reads a shredded event with its fallback.

**Enforcing the key and index rule in the analyzer.** Catches it at compile time where it can, but
the analyzer does not see a fluent model built in `OnModelCreating` reliably. The model at start is
the authoritative mapping and catches every case.

**A package `GaWeCodes.Thessera.Gdpr.EfCore`.** Keeps the Gdpr package free of EF Core too, but adds
a package to version and wire for one seam. The seam in Core achieves the same separation, the way
`IJsonSerializationContributor` already does for Marten.

**The Gdpr package referencing EF Core directly.** Simplest to write, but every Marten-only
consumer would pull EF Core in.

**Requiring a `[DataSubject]` on every owned type.** Keeps Gdpr's per-type check uniform, but makes
an address or a note repeat the subject of the state that owns it, and gets it wrong when the
part is copied. A part belongs to its aggregate, so it inherits the subject the way it inherits the
aggregate's lifecycle.

**Encrypting legacy plaintext only when its value changes.** The narrowest change, but a column
that never changes stays readable for good. Encrypting on every write and a backfill for the rest
close that gap.

**Raising the version in the backfill.** Would make the rewrite visible to optimistic concurrency,
but the state did not change; a concurrent command would fail for nothing. The unchanged version
still detects a concurrent write, after which the batch is read again.

**Throwing on plaintext of an erased subject.** Keeps `Protect`'s rule, but leaves the plaintext in
the table forever, since nothing can encrypt it under a key that no longer exists.

**Extending 0031.** Records here are append-only, and this one decides a seam, a mapping and a
runtime rule of its own.

## Amendment (2026-12-10)

The mapping above said the convention needs no service, so the model stays cacheable. That sentence
is replaced: the constructor parameters the convention bound used to be collected in a process-wide
static, which two models building concurrently could cross-contaminate — the "Global Data" smell
(Fowler, *Refactoring*, 2nd ed.). They now live in a registry that EF Core's internal service
provider owns, injected into the convention and the parameter binding factory alike. The model stays
cacheable all the same, because the model cache lives in that very provider: a provider that
rebuilds the model also refills its registry, and contexts sharing a provider share both.

Two smaller corrections ride along. A marked property must now offer a setter — an `init` accessor
is enough — and the host refuses to start when it does not; the earlier fallback wrote the decrypted
value into a compiler-named backing field, an implementation detail no contract guarantees. And the
binding factory, asked to bind a parameter it recognizes on an entity type that has no matching
marked property, throws a named `InvalidOperationException` instead of returning a null binding the
type system was told to ignore — an exception for the exceptional case rather than a corrupt
sentinel (Framework Design Guidelines on exception throwing).

One limitation of the subject scope is accepted and recorded here. The scope that hands the data
subject to the JSON converters is ambient — an `AsyncLocal` stack pushed in `OnSerializing` and
popped in `OnSerialized` — because System.Text.Json converters never see the instance that owns the
value they write, and Marten, not Thessera, owns the call that serializes, so no `try`/`finally`
can bracket it. When serialization throws between the two callbacks, System.Text.Json never calls
`OnSerialized`, and the entry stays on the stack of that async flow. Correctness does not suffer:
every type with marked properties pushes its own owner before any of its converters reads the
scope, so a stale entry is never the one a converter sees. The cost is a few object references the
execution context keeps alive — accepted over wrapping Marten's serializer in a decorator for a
bounded leak on a path that is already failing.
