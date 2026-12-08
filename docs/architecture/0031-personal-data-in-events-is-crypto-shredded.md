# 0031 — Personal data that must live in events is crypto-shredded

- **Status:** Superseded by [0040](0040-a-domain-event-carries-the-personal-data-its-state-needs.md)
  for which aggregates need the package — every one whose state is personal, not only an
  event-sourced one; superseded by
  [0041](0041-the-master-key-lives-in-a-kms-and-rotates-there.md) for where the master key lives and
  how it rotates; unchanged otherwise.
- **Date:** 2026-12-02

## Context

Erasure as decided in [0027](0027-an-aggregate-is-removed-through-its-repository.md) rests on one
piece of guidance: events carry identities, not personal data. Then the stream deletion erases the
aggregate, and the copies of its events in the inbox and dead-letter storage hold nothing personal
while retention ([0029](0029-dead-letters-expire.md)) runs out.

An event-sourced aggregate whose *state* is personal cannot follow that guidance. Its events are
its only persistence; a birth date, a weight or a height that the domain event-sources has to be
in the events, or the aggregate cannot be rehydrated. The consumer that drove 0027 has exactly
this case (issue #36), and the fields in question are health-related data under Art. 9 GDPR.

With personal data in events, physical deletion stops short of these places:

- the inbox and dead-letter copies of the envelopes, until their retention windows close;
- the integration events that carry the data to other services, in their own inboxes,
  dead-letter storage and backups, which the publishing service never reaches;
- every backup of the stores, for the backup's lifetime;
- anything else that serialized the payload — replicas, WAL, exports.

0027 rejected crypto-shredding as Thessera's *default* answer and explicitly left it open as an
addition. This record takes that option up for the case the default cannot reach.

## Decision

A new package, `GaWeCodes.Thessera.Gdpr`, encrypts marked fields per data subject and makes
erasing those fields a key deletion. Ciphertext whose key is destroyed is unreadable everywhere at
once — in the stream, in the message storage, and in every backup that does not also hold the key
— which is precisely what physical deletion cannot do.

- **Marking.** A `[PersonalData]` attribute on a property of a domain event, an integration event
  or an aggregate state declares the field personal. Each marked type also declares which identity is the data subject,
  so the package knows whose key encrypts the field. The attribute lives in `Domain`, where the
  events are declared, so marking a field costs the domain no dependency on cryptography.
- **Where encryption happens.** On the serialization paths where the payload gets persisted. The
  first cut covers the Marten event store and the envelope payloads in Wolverine's message storage
  (outbox, inbox, dead-letter): both serialize through the same System.Text.Json options, so one
  mechanism reaches both. Integration events are in the first cut too: Wolverine serializes one
  once, and the same bytes go to the outbox, across the broker and into the receiving service's
  inbox and dead-letter storage, so a marked field stays ciphertext along the whole way. EF Core
  columns of a state-stored aggregate follow in a later cut. In memory, the domain and every
  handler always see plaintext; encryption is a persistence concern, not a domain one.
- **The key store is shared across services.** A key belongs to its data subject, not to a
  service. The service that owns the subject creates, deletes and tombstones its keys; a service
  that receives integration events carrying marked fields reads them and nothing else. The seam
  therefore has a read-only role, and a receiving service is wired with it instead of the owning
  one. Deleting a key shreds every copy of the subject's data in every service at once, backups
  included.
- **Keys.** One data-encryption key per subject, held in a key store. The key store is a seam of
  the package; its default implementation is a PostgreSQL table, and an external KMS plugs in
  behind the same seam. The seam covers keys and tombstones together, so a KMS implementation
  keeps the tombstones beside its keys.
- **Where the default key store lives.** It takes a connection string of its own, and the host
  does not start without one — there is no fallback to the aggregate store's database. Only a
  database of its own can be backed up apart from the data, and keys backed up with the data
  would come back with every restore. The schema name is fixed by the package, and the schema is
  created according to the owning host's infrastructure provisioning, as Marten's and Wolverine's
  are; a host wired read-only never creates it.
- **Master key.** The keys are stored wrapped by a master key the consumer supplies from its
  configuration or secret store, and the host does not start without one. A dump of the key store
  alone decrypts nothing.
- **Erasure.** One operation of the package: it deletes the subject's key and writes a tombstone —
  the subject's identifier and the time of erasure — in one transaction of the key store, then
  sends the erasure command the consumer registered for a subject. That command removes the
  subject's aggregates through `RemoveAsync`
  ([0027](0027-an-aggregate-is-removed-through-its-repository.md)), fanned out by domain-event
  policies ([0028](0028-domain-event-policies-turn-an-event-into-commands.md)) where a subject
  spans several. Every step is idempotent.
- **Erasure is re-applied at start.** When the owning host starts, the package re-sends the erasure
  command for every tombstone still within its retention. It only enqueues them through the
  outbox; the start does not wait for them to be handled. A data restore therefore cannot bring
  an erased aggregate back for longer than until the next start, and an erasure whose command was
  lost after the key was deleted completes on the next start as well.
- **Tombstones expire.** A tombstone is needed only as long as a backup of the data older than the
  erasure exists. Its retention is a mandatory setting the consumer couples to its own backup
  retention; the owning host does not start without it, and tombstones past it are deleted.
- **Replay survives the shredding.** Reading an event whose subject's key is gone must still
  produce a valid event: the shredded field carries the fallback declared at its marking, and the
  default of its type where none is declared — never an exception. A stream must stay
  rehydratable after the shredding, because projections, rebuilds and late consumers will still
  meet it.
- **Crypto agility.** The persisted format of an encrypted field carries an algorithm and key
  version, so the scheme can change without rewriting history.

The package is an addition, not a replacement. 0027's physical deletion remains the default
erasure, 0029/0030 remain the bound for everything nobody marked, and a consumer that keeps
personal data out of its events never needs this package.

## Consequences

- An encrypted field is a persisted format. Once shipped, the layout of ciphertext, algorithm
  version and key reference changes only by addition, the same discipline as
  [0021](0021-a-stored-domain-event-changes-only-by-addition.md).
- The key store is backed up on its own and is not restored with the data. It is restored only
  when it is itself lost; erasures between its last backup and the loss are then lost with it, so
  its backup interval bounds that window. This is the consumer's operation to run, and the
  package's README has to say so.
- A consumer registers the command that erases a subject. The package decides when it is sent,
  never what it removes.
- Every start re-sends the erasure commands of the tombstones within retention, from every
  instance of the owning service that starts. Idempotence makes that safe; the tombstone retention
  bounds its cost.
- A receiving service depends on the owning service's key store: it cannot read a marked field
  while that store is unreachable, and it holds the master key too. That coupling is the price of
  shredding every copy with one deletion. A receiving service also handles the owning service's
  removal event to delete what it derived and stored itself — the key deletion does not reach
  plaintext a handler copied out.
- Read models still hold plaintext. A projection that wrote a marked field into its rows keeps it
  until the removal event clears them — shredding does not reach what a consumer copied out.
- The key store is itself a record of subjects. Its keys and its tombstones hold pseudonymous
  identifiers, not the data, and both are deleted — a key at erasure, a tombstone at the end of its
  retention — but their existence, retention and backups belong in the consumer's records of
  processing.
- The legal footing is stated honestly: ciphertext without a key is widely, but not universally,
  accepted as erased. A consumer whose authority does not accept it still has 0027.
- Serialization pays for a lookup and a cipher per marked field. Unmarked types pay nothing.
- The marker alone protects nothing. A consumer that marks fields in `Domain` but never wires the
  package persists them in plaintext.
- Until EF Core columns follow, a state-stored aggregate with marked fields is not shredded; 0027's
  physical deletion is its erasure.

## Alternatives considered

**Only a table in the consumer's store.** Works without further infrastructure, but leaves a
consumer whose regulator expects keys in a KMS or an HSM without a way there. The table stays as
the default behind the seam.

**Only an external KMS.** Keeps keys physically apart from the data, but puts a network call into
serialization, makes every read and write depend on the KMS being reachable, costs per key, and
leaves the consumer to write the implementation before anything works. Available behind the seam,
not required.

**The consumer keeps the record of erasures.** Leaves the package smaller, but splits one erasure
across two systems: a key deleted without its record cannot be re-applied after a restore. The
tombstone is written in the same transaction as the key deletion, which only the key store can
do.

**Re-applying erasures only on demand.** An explicit call after a restore costs no start-up time,
but depends on someone remembering it after every restore. Re-applying at start cannot be
forgotten, and the tombstone retention keeps its cost bounded.

**Every service encrypts its copies with keys of its own.** Keeps the services decoupled, but
Wolverine serializes an integration event once and stores and sends the same bytes; encrypting per
service would mean sending plaintext across the broker and intervening in Wolverine's message
store on both sides, and every receiving service would need a key store of its own and its own
erasure of every subject.

**Leaving integration events to retention.** Unmarked integration events are bounded by
[0029](0029-dead-letters-expire.md) and [0030](0030-integration-events-dead-letter-into-the-message-store.md),
but never in the receiving service's backups. Rejected for marked fields, for the same reason as
shorter retention below.

**Keep personal data out of events by design.** The right answer where it works, and 0027's
guidance stands. Rejected as the *only* answer: an event-sourced aggregate whose state is personal
cannot comply by design, and demanding a state-stored split everywhere would make the store choice
a compliance decision rather than a wiring one — the opposite of what Thessera promises.

**Shorter retention instead of encryption.** Tightening the dead-letter and inbox windows shrinks
the copies but never reaches backups, and a window short enough to matter starts deleting messages
an operator still needs. Retention stays what it is: the bound for unmarked data.

**Rewriting streams to scrub fields.** A migration that rewrites events without the personal
fields falsifies history, breaks the append-only contract of the event store, and still does not
reach backups. Rejected.

**Tokenization behind an external service.** Storing a token in the event and the value in a
vault moves the problem rather than solving it: every reader now depends on the vault being
reachable, and replay of old events fails exactly when the vault has erased the value — the
fallback problem returns without the cryptography.
