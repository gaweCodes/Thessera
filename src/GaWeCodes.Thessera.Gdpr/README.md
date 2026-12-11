# GaWeCodes.Thessera.Gdpr

Crypto-shredding for personal data in events and in a state-stored aggregate's columns. A field
marked `[PersonalData]` is
encrypted with a key that belongs to its data subject wherever the payload is persisted, and erasing
the subject deletes that key. Every copy of the field — in the event stream, in the state store, in
the outbox, inbox
and dead-letter storage, in another service that received it, and in every backup that does not
also hold the key — becomes unreadable at once. Physical deletion cannot reach those copies; a key
deletion does.

**It reaches what `RemoveAsync` cannot.** Erasing an aggregate through `RemoveAsync` stays the
erasure of the aggregate itself. But an aggregate's state changes only through its events, so
personal data in any aggregate — event-sourced or state-stored — travels in the event that puts it
there, and the copies of that event outlive the removal. This package is for every aggregate whose
state is personal. The decision is recorded in
[ADR 0031](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0031-personal-data-in-events-is-crypto-shredded.md),
its extension to a state-stored aggregate's columns in
[ADR 0038](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0038-personal-data-in-state-columns-is-crypto-shredded.md),
and its reach to every aggregate whose state is personal in
[ADR 0040](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0040-a-domain-event-carries-the-personal-data-its-state-needs.md).

It also keys an identity that must stay findable — an identity provider's issuer and subject, say —
by a keyed pseudonym instead of the identity itself; see [Keyed pseudonyms](#keyed-pseudonyms).
## When you need this package

- An aggregate keeps personal data — a birth date, a weight, a name — in its state, and so in the
  events that put it there.
- Integration events carry personal data to other services, and erasing the subject has to reach
  their copies too.
- A state-stored aggregate (EF Core) keeps personal data in its columns, and your backups of the
  state store must become unreadable for an erased subject.
- Your backups of the data are kept longer than an erasure may take to become effective.
- An identity has to be a key — unique, and loadable by — but must not reach the stores, the
  messages or the backups in plaintext.

## When you don't

- None of your aggregates keeps personal data in its state, so your events carry identities only.
  `RemoveAsync` already erases everything, and dead-letter retention bounds the copies; there is
  nothing to shred.
- A column has to be searched, sorted or constrained by its personal value. An encrypted column can
  only be read back; key such a lookup by a [keyed pseudonym](#keyed-pseudonyms) instead.
- Your supervisory authority does not accept ciphertext without a key as erased. Then physical
  deletion is your only erasure, and personal data must stay out of your aggregates, because
  whatever their state holds is in their events too.

## Install

```bash
dotnet add package GaWeCodes.Thessera.Gdpr
```

Requires .NET 10 (`net10.0`) and PostgreSQL for the default key store. Brings
`GaWeCodes.Thessera.Wolverine` and `Npgsql`. The marking attributes live in
`GaWeCodes.Thessera.Domain`, so the domain takes no dependency on this package or on cryptography.

## Getting started

The [CryptoShredding example](../../Examples/Erasure/CryptoShredding/README.md) wires all of the
following into an owning and a receiving service.

### 1. Mark the personal fields and their subject

```csharp
using GaWeCodes.Thessera.Domain.Privacy;

[EventName("patient-registered-v1")]
public sealed record PatientRegistered(
    [property: DataSubject] PatientId PatientId,
    [property: PersonalData] string Name,
    [property: PersonalData(Fallback = "1900-01-01")] DateOnly BirthDate) : DomainEvent;
```

`[DataSubject]` names whose key encrypts the type's personal fields: a typed key, a `Guid`, a
non-negative `int` or `long`, or a non-empty `string`. Every type with a `[PersonalData]` property
needs exactly one; a host whose domain events or subscribed integration events break that rule does
not start, and the message names the type.

`Fallback` is what the field reads as once its subject is erased, written in the form JSON turns
into the property's type. Without one, the field reads as the default of its type. Either way a
shredded event still deserializes, so streams stay rehydratable and projections, rebuilds and late
consumers keep working.

### 2. Register the command that erases a subject

```csharp
public sealed record ErasePatient(PatientId PatientId) : ICommand;

public sealed class ErasePatientHandler(IRepository<Patient, PatientId> repository) : ICommandHandler<ErasePatient>
{
    public async Task<Result> HandleAsync(ErasePatient command, CancellationToken cancellationToken)
    {
        var patient = await repository.GetByIdAsync(command.PatientId, cancellationToken);
        if (patient is not null)
        {
            patient.Erase();
            await repository.RemoveAsync(patient, cancellationToken);
        }

        return Result.Success();
    }
}
```

The package decides *when* this command is sent, never *what* it removes. It must be idempotent: it
is sent again at every start for as long as the subject's tombstone is retained, so a missing
aggregate is success, not a failure. Where a subject spans several aggregates, let a domain-event
policy fan the removal out.

### 3. Wire the owning service

```csharp
using GaWeCodes.Thessera;

builder.AddThessera(options =>
{
    options.AddHandlersFrom(typeof(ErasePatientHandler).Assembly);
    options.AddDomainEventsFrom(typeof(Patient).Assembly);
    options.UseMartenEventStore(writeConnectionString);

    options.UseGdpr(
        keyStoreConnectionString,
        services => new DevelopmentMasterKey(
            builder.Configuration["Gdpr:DevelopmentMasterKey"]!,
            services.GetRequiredService<IHostEnvironment>()),
        tombstoneRetention: TimeSpan.FromDays(90),
        subjectId => new ErasePatient(new PatientId(Guid.Parse(subjectId))));
});
```

The service that owns the subjects creates, deletes and tombstones their keys. It needs a store,
because the erase command travels through the durable outbox.

- `keyStoreConnectionString` points to a database **of its own**, never the aggregate store's.
  There is no fallback: keys kept with the data would come back with every restore of it.
- The second argument creates the master key, an `IMasterKey`. Every stored key is wrapped under
  it, so a dump of the key store alone decrypts nothing. **Losing it loses every personal field for
  good.**
  - In development, `DevelopmentMasterKey` takes 32 random bytes, Base64-encoded — for example
    `Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))`, generated once. It cannot be
    rotated, and outside the `Development` environment it refuses to be created.
  - Everywhere else, the master key lives in a key management service and never leaves it.
    [`GaWeCodes.Thessera.Gdpr.OpenBao`](../GaWeCodes.Thessera.Gdpr.OpenBao/README.md) keeps it in
    OpenBao Transit; for another KMS, implement `IMasterKey`. See
    [Rotating the master key](#rotating-the-master-key).
- `tombstoneRetention` is how long an erasure keeps being re-applied. Make it at least as long as
  you keep your oldest backup of the data.
- The last argument turns a subject's id — the `[DataSubject]` value as text — into the erase command
  from step 2.

### 4. Erase a subject

```csharp
using GaWeCodes.Thessera.Application.Privacy;

public sealed class ForgetPatientHandler(IDataSubjectEraser eraser) : ICommandHandler<ForgetPatient>
{
    public async Task<Result> HandleAsync(ForgetPatient command, CancellationToken cancellationToken)
    {
        await eraser.EraseAsync(command.PatientId, cancellationToken);
        return Result.Success();
    }
}
```

`EraseAsync` deletes the subject's key and writes its tombstone — the subject's id and the time of
erasure — in one transaction of the key store, then sends the erase command. From that moment the
subject's personal fields are ciphertext nobody can read, and writing new personal data for the
subject throws `DataSubjectErasedException` for as long as its tombstone is retained. Calling it
twice is harmless.

`IDataSubjectEraser`, `IDataSubjectKeyCheck` and `DataSubjectErasedException` live in
`GaWeCodes.Thessera.Application.Privacy`, so an application layer uses them without referencing this
package. A command whose write hits an erased subject does not fail as an exception: the dispatcher
turns it into a `NotFound` failure with the code `gdpr.data_subject_erased`
(`DataSubjectErasedException.FailureCode`), and a domain-event policy that sends such a command does
not retry it — the subject is gone, and a retry would only fail again.

### 5. Wire a receiving service

```csharp
options.UseGdprReadOnly(
    ownersKeyStoreConnectionString,
    _ => new OpenBaoTransitMasterKey(readerRoleOfTheOwnersMasterKey));
```

A key belongs to its subject, not to a service. A service that receives integration events with
marked fields reads the owning service's keys and nothing else: it never creates, deletes or
tombstones one, and never creates the schema. Read access to `thessera_keys.data_subject_keys`
suffices, and a master key that may only unwrap — in OpenBao, a role with `decrypt` alone. It
depends on the owning key store and the master key being reachable to read a marked field, and it
still handles the owner's removal event to delete whatever it derived and stored itself.

It may mark personal fields in its own events and messages, too. They are encrypted with the key
the owning service created for the subject, exactly as on the owner, and are shredded with it. What
the receiving service cannot do is create that key: writing personal data for a subject that has
none — not yet created by the owner, or erased — throws an `InvalidOperationException`. So it writes
personal data of a subject only once it has learned of the subject from the owner. For up to a
minute after an erasure, a key still cached on the instance encrypts as well; what it writes then
becomes unreadable with everything else once the last cached copy expires.

### 6. Let something create the key store's schema

The key store lives in the fixed schema `thessera_keys`. The owning host creates it when you say
`ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)`, as Marten and Wolverine do with
theirs. Otherwise create it in your migrations:

```sql
CREATE SCHEMA IF NOT EXISTS thessera_keys;
CREATE TABLE IF NOT EXISTS thessera_keys.data_subject_keys (
    subject_id text PRIMARY KEY, wrapped_key text NOT NULL, master_key_version integer NOT NULL,
    created_at timestamptz NOT NULL);
CREATE INDEX IF NOT EXISTS data_subject_keys_master_key_version
    ON thessera_keys.data_subject_keys (master_key_version);
CREATE TABLE IF NOT EXISTS thessera_keys.data_subject_tombstones (
    subject_id text PRIMARY KEY, erased_at timestamptz NOT NULL);
```

A host whose key store lacks the schema does not start. Neither does one whose key table still has
the layout of an earlier version, without `master_key_version`: recreate the schema, because keys
wrapped in the earlier format cannot be read.

At start, the host also checks the master key against the stored keys. It does not start if a key
is wrapped under a version the master key can no longer unwrap, or if the master key is not the one
the keys were wrapped with — every personal field would be unreadable.

## Personal data in a state-stored aggregate

The same markings protect the columns of an aggregate stored by
`GaWeCodes.Thessera.Persistence.EfCore`. The aggregate state names its data subject and marks its
personal properties:

```csharp
public sealed record PatientState(
    [property: DataSubject] PatientId Id,
    [property: PersonalData(Fallback = "erased")] string? Name) : AggregateState<PatientState, PatientId>
{
    [PersonalData(Fallback = "1900-01-01")]
    public DateOnly BirthDate { get; init; }
}
```

Mark the state's `Id` when the aggregate is the person; mark another property when the data belongs
to someone else, such as an appointment's patient. Map the properties and their column names as
usual — nothing else changes in the `DbContext`.

An owned type of the state — an address, a list of notes — may carry marked properties too. It is
encrypted under its own `[DataSubject]` where it declares one, and otherwise under the subject of
the type holding it, up to the state. A part with no subject on its way to the state stops the host
at start.

- **The column holds the encrypted field as text,** the same JSON as in an event. Migrate a marked
  column to a text type; a configured column type or maximum length of the property no longer
  applies.
- **It is encrypted at commit** when its value changed since the row was loaded, or when it is not
  yet encrypted under its subject. An unchanged, encrypted column keeps its ciphertext.
- **A shredded column loads as its `Fallback`,** or the default of its type, so the erase command
  can still load the aggregate and remove it, now and after every restore.
- **An erased subject's row stays writable** for its unmarked columns. Writing a new value into a
  marked column, or inserting a new aggregate with personal data of the subject, throws
  `DataSubjectErasedException` on the owning service — a command ends in the
  `gdpr.data_subject_erased` failure — and `InvalidOperationException` on a receiving one.
- **A `byte[]` property may be marked.** A change made inside the array, without assigning a new
  one, is detected by comparing its content and encrypted at commit like any other change. Its public
  property hits `CA1819`; suppress it on that property with a `Justification`.
- **A marked property needs a setter.** An `init` accessor is enough — records and `{ get; init; }`
  properties qualify. The decrypted value is restored through it on load; a get-only property stops
  the host at start.
- **A marked column is never used to find a row.** A marked property that is part of a key, an
  index or the concurrency token, that sits in a complex type, or whose owned type is mapped to JSON,
  stops the host at start. A LINQ query over it fails, because it is no longer mapped.
- **A row written before the package was wired** reads as it was stored, and any commit of its
  aggregate encrypts all of its plaintext columns. For the rows nothing writes, run the backfill of
  `GaWeCodes.Thessera.Persistence.EfCore` once
  after the migration that marks them:

  ```csharp
  await app.Services.GetRequiredService<PersonalDataBackfillRunner<ClinicContext>>()
      .EncryptPlaintextAsync(cancellationToken);
  ```

  It works in batches, keeps each state's version, and returns how many states it rewrote; run it
  again until that is zero if the application kept writing meanwhile.
- **Plaintext of an erased subject is overwritten,** by a commit or the backfill, with a field whose
  key is discarded at once, so it loads as its `Fallback` like any shredded column. A host wired with
  `UseGdprReadOnly` cannot tell an erased subject from one whose key was never created, so it leaves
  such plaintext as it is and its own erasure removes the row.

## Rotating the master key

A master key in a KMS is versioned there. Rotating it never touches the personal data; it moves the
stored data-subject keys to the master key's newest version, as decided in
[ADR 0041](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0041-the-master-key-lives-in-a-kms-and-rotates-there.md):

1. Rotate the master key in the KMS. New keys are wrapped under the new version at once; the older
   versions keep unwrapping.
2. Re-wrap the stored keys on the owning service:

   ```csharp
   var rewrapped = await app.Services.GetRequiredService<IDataSubjectKeyRewrapper>()
       .RewrapAsync(cancellationToken);
   ```

   The KMS unwraps and wraps each key internally, so no data-subject key reaches the service. The
   run is safe while the service serves requests and safe to repeat; a key erased meanwhile stays
   erased. It returns how many keys it moved — zero once none is left behind.
3. Retire the older versions in the KMS, once step 2 returned zero. A copy of the key store taken
   before the rotation is then worthless.

Retiring too early stops every host at start with the number of keys left behind. The
[OpenBao package](../GaWeCodes.Thessera.Gdpr.OpenBao/README.md#rotating-the-master-key) shows the
three steps against OpenBao. `DevelopmentMasterKey` has a single version and cannot be rotated.

A data-subject key itself never rotates: it encrypts events that are never rewritten, so every
earlier version would have to stay anyway, and erasure deletes exactly one key. The master key is
what carries the rotation.

## When the stored format changes

Every encrypted field carries its format version, its algorithm and its key version, so a later
release can write a new form while still reading the old one. How that change reaches your services
is decided in
[ADR 0042](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0042-an-encrypted-field-is-read-forever-and-written-only-once-every-reader-knows-it.md):

- **Old forms are read forever.** Stored fields are never rewritten into a new form, and no release
  stops reading a form an earlier one wrote.
- **Readers first.** A release that introduces a form only reads it; a later release, whose notes
  say so, starts writing it. Move every service that shares the key store or receives the owning
  service's integration events to the reading release before any of them moves to the writing one.
- **An unknown form is refused.** A service that meets a form it does not know throws a
  `JsonException` naming the form — it was written by a newer release, and the order above was
  skipped. The field is not read as erased.
- **A damaged field is a `JsonException` too**, naming the property that is missing or malformed.
  Intact layout whose authentication fails — tampered with, or under another subject — stays a
  `CryptographicException`.

## Operating it

- **Back the master key up apart from the data**, and the key store too. In a KMS, that is the
  KMS's own backup.
- **Back the key store up on its own, and never restore it with the data.** Restore it only when
  it is itself lost. Erasures between its last backup and the loss are lost with it, so its backup
  interval bounds that window.
- **Restoring the data is safe.** At every start the owning host re-sends the erase command for
  every tombstone still within retention, so a restored aggregate of an erased subject is gone
  again once that command is handled. The start enqueues the commands and does not wait for them.
  Every instance that starts does this; idempotence makes it safe and the retention bounds its cost.
- **Tombstones expire.** At start, tombstones past `tombstoneRetention` are deleted.
- **A migration job leaves keys and erasures to its service.** A host that says
  `RunAsMaintenanceJob()` reads keys but never creates one, and neither re-sends erase commands nor
  deletes expired tombstones; the service does both at its next start. It still needs the master
  key, but only to unwrap, and creates the schema when it says
  `ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)`
  ([ADR 0049](../../docs/architecture/0049-a-migration-job-runs-the-services-composition-as-a-maintenance-job.md)).
  It needs no pseudonym secrets unless it computes pseudonyms itself (see
  [Keyed pseudonyms](#keyed-pseudonyms)).
- **The key store is a record of subjects.** Its keys and tombstones hold pseudonymous ids, not the
  data, and both are deleted in time — but their existence, retention and backups belong in your
  records of processing.

## How it behaves

- **In memory, everything is plaintext.** The domain and every handler see the real values;
  encryption happens only where Thessera's JSON serialization persists a payload — the Marten event
  store and Wolverine's message storage, integration events included — and in the marked columns of
  a state-stored aggregate. The same ciphertext travels
  across the broker into the receiving service.
- **The persisted field** is an object holding a format version, the algorithm (AES-256-GCM), a key
  version, the subject id, the nonce and the ciphertext. Its layout only grows, so the scheme can
  change without rewriting history — see [When the stored format changes](#when-the-stored-format-changes).
  Readers do not depend on the order of its properties — PostgreSQL's `jsonb` reorders them.
- **`null` is not encrypted.** A null field stays null; there is nothing personal in it.
- **Binary data grows by about 1.8 times.** A marked `ReadOnlyMemory<byte>` in an event or a
  `byte[]` in a state column is written as Base64 inside JSON, and its ciphertext again as Base64.
  That suits a signature or a thumbnail. For a photo or a document, keep the bytes outside — in a
  blob store, encrypted per subject or deleted on erasure — and mark only the reference to them, the
  *forgettable payload* or *claim check* pattern. Once shredded, a `ReadOnlyMemory<byte>` reads as
  empty, and a `byte[]` as `null`, or as an empty array with `Fallback = ""`.
- **Data written before the package was wired** reads as it was stored, in plaintext. In an event it
  is shredded only by erasing the aggregate itself; in a state-stored column it is encrypted by the
  next commit or by the backfill.
- **Keys are cached for one minute per instance.** The instance that erases a subject forgets its
  key at once; another instance, or a receiving service, may still decrypt for up to that minute.
- **An integration event not yet sent when its subject is erased is dropped.** A domain event is
  mapped to its integration events, and they are serialized, only when the outbox relays it. If the
  subject was erased in between, serializing throws `DataSubjectErasedException`; Wolverine retries
  storing the outgoing message, then discards it and logs an error. It reaches no dead-letter queue,
  and the domain event's projections and policies still run. The receiving service never sees data
  it would only have to erase again.
- **No exception message names a subject.** A subject's id is pseudonymous, which still makes it
  personal data, and a message ends up in logs and traces that no erasure reaches. A failure names
  the type, the property or the key store instead.
- **Each marked field costs** a key lookup — mostly a cache hit — and one cipher operation on
  every write and read. Types without marked fields pay nothing.

## Extending it

The master key is a seam of its own. To keep it in another KMS, implement `IMasterKey` — create a
key, unwrap it synchronously and asynchronously, re-wrap it under the latest version, and report
which versions exist — and return it from the factory you pass to `UseGdpr` or `UseGdprReadOnly`.
A wrapped key must not unwrap under another subject's id.

The PostgreSQL table is the default key store, not the only one. To keep keys in a KMS or an HSM,
implement `IDataSubjectKeyStore` — keys *and* tombstones, because a key deleted without its
tombstone cannot be re-applied after a restore — and pass it to the `UseGdpr` overload that takes a
factory. Its `GetOrCreateKey` throws `DataSubjectErasedException` for a subject with a tombstone. A
receiving service implements `IDataSubjectKeyReader` and passes it to
`UseGdprReadOnly`. Keys are 32 bytes; a key store that returns anything else stops the read with an
error that names the subject. Serialization calls the synchronous `FindKey`; `IDataSubjectKeyCheck`
calls `FindKeyAsync`, which by default calls `FindKey` — implement it too if your lookup does I/O, so
the check does not block, as decided in
[ADR 0037](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0037-a-key-reader-finds-a-key-asynchronously.md).

## Keyed pseudonyms

An encrypted value cannot be a key: the same identity does not encrypt to the same value twice, so
nothing can be loaded by it. A keyed pseudonym can. It is an HMAC-SHA256 of the identity under a
secret of yours — the same identity always gives the same pseudonym, but without the secret it
can neither be computed nor traced back. The decision is recorded in
[ADR 0032](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0032-a-findable-identity-is-keyed-by-a-versioned-hmac-pseudonym.md).

Wire it with every secret you hold, by version, and name the one to compute with:

```csharp
builder.Services.AddThessera(options => options
    .UseKeyedPseudonyms(
        currentSecretVersion: 1,
        secrets: new Dictionary<int, string> { [1] = builder.Configuration["Pseudonyms:Secret1"]! }));
```

A secret is at least 32 random bytes, Base64-encoded, such as `openssl rand -base64 32` prints. It
needs neither a key store nor messaging, and it combines with `UseGdpr` and `UseGdprReadOnly`.

The secrets are checked when the host starts: a service with a missing, malformed or duplicated
secret refuses to start. A migration job that calls `RunAsMaintenanceJob()` skips the check, so it
can run the service's composition without the secrets — unless it computes pseudonyms itself, for
example in a rebuild. The decision is recorded in
[ADR 0050](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0050-pseudonym-secrets-are-checked-when-the-host-starts.md).

A handler takes `IPseudonymizer` from `GaWeCodes.Thessera.Application.Privacy` — the contract lives
in `Application`, so the handler's project does not depend on this package — and keys by the
pseudonym's `Value`:

```csharp
var pseudonym = pseudonymizer.Compute("sign-in", command.Issuer, command.Subject);
var login = await logins.FindAsync(new LoginKey(pseudonym.Value), cancellationToken);
```

- **The purpose is mandatory.** It keeps pseudonyms of one identity for different uses unlinkable;
  keep it constant once you persist pseudonyms under it.
- **The parts are hashed as given.** Normalize case or Unicode form first if your identity provider
  treats them as equal; an OpenID Connect `sub` is case-sensitive, so it is usually left alone.
- **`Value` is `<version>:<hash>`.** Persist it as it is; `Pseudonym.Parse` reads it back. The format
  only grows.

### Replacing the secret

Replace a secret when it leaked, not on a schedule: every stored pseudonym has to be re-keyed.

1. Add the new secret under the next version on every instance, and leave `currentSecretVersion`
   alone. A secret newer than the current one is allowed, so a rolling deployment can stage it.
2. Switch `currentSecretVersion` to it, in one short step — while instances disagree, a first
   sign-in on each of two of them can create two entries for one identity.
3. Re-key on use: look up under `Compute` first, and on a miss under each pseudonym of
   `ComputeUnderEverySecret`. On a hit under an older version, remove the old entry through
   `RemoveAsync` and add it under the current pseudonym, in the same command. `SecretVersion` says
   which entries are still due.
4. Remove the old secret once nothing keyed under it is left that you still need to find.

### Operating it

- **Back the secret up like the master key** — apart from the data. Losing every copy loses every
  mapping keyed under it; nothing can be found again.
- **Keep it apart from the master key.** They are replaced, leaked and backed up independently.
- **A pseudonym is still personal data.** Whoever holds the secret can recompute it from a known
  identity. Erase it with what it identifies, through `RemoveAsync`.
- **The removal event may list the pseudonyms.** Erasing a subject reaches its mappings through the
  event that announces the removal, raised after the subject's key is gone, so it lists their
  pseudonyms unencrypted. That exception is bounded by the secret and by how long your message
  storage, dead letters and backups keep the event; it is recorded in
  [ADR 0035](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0035-a-removal-event-may-carry-the-pseudonyms-it-removes.md).
- **A mapping linked while its subject is erased stays behind.** The removal event lists only the
  mappings the subject knew of. Repair it on read and sweep it, as decided in
  [ADR 0036](https://github.com/GaWeCodes/Thessera/blob/main/docs/architecture/0036-a-mapping-left-behind-by-an-erasure-is-repaired-on-read-and-swept.md):
  `IDataSubjectKeyCheck`, wired by `UseGdpr` and `UseGdprReadOnly`, answers whether the subject
  still has a key, asking the key store on every call without the cache. The command that resolves
  a mapping removes it and succeeds with "no subject" when the answer is no, and a periodic job
  sends one such command per mapping:

  ```csharp
  if (!await keys.HasKeyAsync(login.PatientId, cancellationToken))
  {
      login.Unlink();
      await logins.RemoveAsync(login, cancellationToken);
      return new SignInResponse(null);
  }
  ```

  A subject that never had a key answers no as well, so link a mapping only to a subject whose key
  already exists.

## Limits

- **Read models still hold plaintext.** A projection that copied a marked field into its rows keeps
  it until it handles the removal event; shredding does not reach what was copied out.
- **EF Core complex types cannot carry marked properties.** Owned types can.
- **An owned type without a `[DataSubject]` of its own is safe only inside its state.** Put into a
  message on its own, its marked property has no subject and the serialization throws.
- **The marker alone protects nothing.** Without this package wired, a marked field is persisted in
  plaintext.
- **The legal footing**: ciphertext without its key is widely, but not universally, accepted as
  erased. Check with your supervisory authority.
- **`net10.0` only**, and **not trim-safe or AOT-safe**.

## The family

Our packages. Exactly two of them are a choice you make; the rest follow from it.

- `GaWeCodes.Thessera.Domain` — aggregates, entities, domain events, typed keys, rules. BCL only.
- `GaWeCodes.Thessera.Application` — CQRS, persistence and integration-event contracts,
  `Result`/`Failure`. Contracts only, no runtime.
- `GaWeCodes.Thessera.Core` — composition root, dispatcher, projections, startup checks. No Wolverine.
- `GaWeCodes.Thessera.Wolverine` — the runtime that owns the outbox. Arrives with either store.
- `GaWeCodes.Thessera.Persistence.EfCore.Postgres` — **store choice 1**: aggregates as state in PostgreSQL.
- `GaWeCodes.Thessera.Persistence.Marten` — **store choice 2**: aggregates as an event stream in PostgreSQL.
- `GaWeCodes.Thessera.Persistence.EfCore` — the database-agnostic half of choice 1; write your own driver here.
- `GaWeCodes.Thessera.Npgsql` — PostgreSQL error translation and the rebuild gate, shared by both choices.
- `GaWeCodes.Thessera.Messaging.RabbitMq` — opt-in transport. Without one, no integration event leaves the service.
- `GaWeCodes.Thessera.Gdpr` — opt-in crypto-shredding of personal data in events and state columns.
- `GaWeCodes.Thessera.Gdpr.OpenBao` — the master key of `Gdpr` in OpenBao Transit, rotatable there.
- `GaWeCodes.Thessera.Testing` — convention checks and test helpers for all of the above.
- `GaWeCodes.Thessera.Analyzers` — the compile-time twin of those conventions, in every host.

## License

MIT. Source, issues and the full documentation: <https://github.com/GaWeCodes/Thessera>.
