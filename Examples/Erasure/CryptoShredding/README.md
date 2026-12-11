# CryptoShredding

This example erases personal data that has to live in events. [Erasure](../Erasure/README.md) and
[ErasureWithMessaging](../ErasureWithMessaging/README.md) delete what they store and keep the name
out of every message. That is not always possible: an event store is append-only, its backups keep
every event, and sometimes another service genuinely needs the name. Here the personal fields are
encrypted with a key per patient, and forgetting the patient deletes the key, as decided in
[ADR 0031](../../../docs/architecture/0031-personal-data-in-events-is-crypto-shredded.md) and
implemented by [`GaWeCodes.Thessera.Gdpr`](../../../src/GaWeCodes.Thessera.Gdpr/README.md).

Three projects make up the example:

- `CryptoShredding` is the **patients** context and the composition root that starts both services.
  It keeps each `Patient` as a Marten event stream and owns the patients' keys.
- `CryptoShredding.Care` is the **care** context: a service of its own, with its own database (the
  patients database's name plus `_care`) and its own RabbitMQ queue. It keeps one `CarePlan` per
  patient, keyed by the patient's id, holding the patient's name.
- `CryptoShredding.Contracts` holds the integration events both share.

The key store gets a database of its own as well, the patients database's name plus `_keys`. Both
services run in one process only so the example starts with one command.

## What is encrypted

A property marked `[PersonalData]` is encrypted when its event or message is serialized, with the key
of the data subject named by the `[DataSubject]` property of the same type:

- `PatientRegistered` encrypts the name and the birth date.
- `WeightRecorded` encrypts the weight.
- `PatientRegisteredIntegrationEvent` encrypts the name before it crosses the broker.
- `CarePlanState`, the care context's state-stored care plan, encrypts the name in its `patient_name`
  column, and `CarePlanOpened` encrypts it in the domain event that opens the plan.
- `PatientErased` carries no personal data either, so it can still be written once the key is gone; it
  lists the pseudonyms of the patient's logins unencrypted, which reveal nothing without their
  secret — an exception bounded as
  [ADR 0035](../../../docs/architecture/0035-a-removal-event-may-carry-the-pseudonyms-it-removes.md)
  records. `PatientErasedIntegrationEvent` carries the id only.

"Show stored events" in the console menu prints the events as Marten stored them: every marked field
is ciphertext. "Show patient" rehydrates the same events and shows plaintext, because the key still
exists.

## The receiving service

The care context reads the encrypted name with the patients context's keys, through
`UseGdprReadOnly`: it may read those keys but never create or delete one. It therefore starts only
after the patients context's migration job, which creates the key store's schema.

What the care context copies into its own store is encrypted again, under the patient's key: the
care plan is state-stored with EF Core, and its `[PersonalData]` column is crypto-shredded as
decided in
[ADR 0038](../../../docs/architecture/0038-personal-data-in-state-columns-is-crypto-shredded.md).
"Show care plan" in the console menu prints the decrypted name next to the column as stored. The
care context still subscribes to `patients.patient-erased` and erases its care plan, exactly as in
ErasureWithMessaging: the key only reaches the name, not the plan itself. Its inbox only holds the
encrypted message, and that becomes unreadable with the key. The care context caches a key for up
to a minute, so it may still decrypt a late message within that minute after the erasure.

A host that only reads keys cannot write personal data for a patient whose key is gone. So
`OpenCarePlanHandler` asks `IDataSubjectKeyCheck` first, and opens no plan for a patient that was
erased before the announcement arrived: there is nothing left to copy.

### Plaintext written before

Care plans written before the name was marked still hold it in plaintext. The next commit of a plan
encrypts it; "Encrypt plaintext care plans" in the console menu runs
`PersonalDataBackfillRunner<CareDbContext>`, which encrypts the plans nothing writes. Because the care
context only reads keys, it cannot tell an erased patient from one whose key it simply cannot find,
and leaves such a name as it is; its own erasure removes the plan.

## What forgetting a patient does

"Forget patient" sends `ForgetPatient`, which hands the patient's id to `IDataSubjectEraser`. The
eraser deletes the key, records a tombstone for the patient, and sends `ErasePatient`, which removes
the stream through the repository and publishes `PatientErased`. From then on:

- every copy of the patient's personal data that is still encrypted — in a backup, in an inbox, in a
  dead letter — reads as its fallback: `[erased]` for the name, `1900-01-01` for the birth date, and
  the type's default for a field without a fallback, so `0` for the weight;
- a command that writes personal data for the patient again ends in a `NotFound` failure with the
  code `gdpr.data_subject_erased`, because the key store refuses to create a new key for a
  tombstoned subject;
- an integration event that was published but not yet sent when the patient was forgotten cannot be
  encrypted any more, so it is dropped: Wolverine logs an error and discards it, it lands in no
  dead-letter queue, and the care context never opens a care plan for the patient.

## Restoring a backup

Restoring an older backup of the event store brings the patient's stream back, but not its key.
The stream reads as fallbacks, recording a weight on it throws, and at the next start the host
re-applies every tombstone younger than `TombstoneRetention` by sending `ErasePatient` again, which
removes the stream once more. Keep `TombstoneRetention` at least as long as the oldest backup you
might restore. The key store is backed up on its own and never restored together with the data,
because an older key store would bring the deleted keys back; restore it only when it is itself lost.

## The stored format

"Show stored events" shows each marked field as an object: `$pd` is its format version, `alg` the
algorithm, `kv` the key version, `sub` the patient, `iv` the nonce and `ct` the ciphertext. A later
release of the Gdpr package may write a new form; it reads every older one forever, as decided in
[ADR 0042](../../../docs/architecture/0042-an-encrypted-field-is-read-forever-and-written-only-once-every-reader-knows-it.md).

Because the name crosses the broker, the care context reads what the patients context writes. Update
the care context to a release that reads a new form before the patients context moves to the release
that writes it. Skip that order and the care context refuses the field with a `JsonException` naming
the form it cannot read — the example's tests simulate exactly that by raising a stored `$pd`. A
patient's key keeps version `1` for life; what rotates is the master key, below.

## The master key

The patients' keys are stored wrapped with a master key. The example wraps them with
`DevelopmentMasterKey` and a fixed key in `CryptoShreddingApplication.DefaultMasterKey`, so it starts
without a key management service; both hosts run in the `Development` environment, the only one in
which `DevelopmentMasterKey` agrees to be created. Never use a key from source code anywhere else:
whoever holds it and a copy of the key store can read every personal field. Set
`THESSERA_EXAMPLE_MASTER_KEY` to try another one; both services must use the same key.

Outside development the master key lives in a KMS and never reaches the service. The example runs
that path too, with [`GaWeCodes.Thessera.Gdpr.OpenBao`](../../../src/GaWeCodes.Thessera.Gdpr.OpenBao/README.md):
an operator provisions OpenBao once, hands each service nothing but an address, a key name and its
own AppRole credentials, and both hosts pass an `OpenBaoTransitMasterKey` instead — the patients
context with the role that may create and re-wrap keys, the care context with the one that may only
unwrap them. The application never sees a root token and never provisions OpenBao itself; that is
the split a real deployment keeps.

### Running it against OpenBao

Start an OpenBao — for a quick local run, `docker run --rm -p 8200:8200 openbao/openbao` serves a
dev-mode server on `http://127.0.0.1:8200`; plain HTTP is accepted on loopback only — and provision
it with the `bao` commands the package's README walks through: create the Transit key with
`derived=true`, one policy and AppRole that may create, decrypt and re-wrap for the patients
context, one that may only decrypt for the care context, and read each role's role id and a secret
id. Then start the example with:

- `THESSERA_EXAMPLE_OPENBAO` — the server's address; setting it switches both hosts to OpenBao and
  requires the rest.
- `THESSERA_EXAMPLE_OPENBAO_KEY` — the Transit key's name.
- `THESSERA_EXAMPLE_OPENBAO_PATIENTS_ROLE_ID` and `THESSERA_EXAMPLE_OPENBAO_PATIENTS_SECRET_ID` —
  the patients context's AppRole.
- `THESSERA_EXAMPLE_OPENBAO_CARE_ROLE_ID` and `THESSERA_EXAMPLE_OPENBAO_CARE_SECRET_ID` — the care
  context's AppRole.

Rotating the master key is the three steps the package's README names, and the console menu covers
the middle one:

1. `bao write -f transit/keys/<key>/rotate` — new keys wrap under the new version, the stored ones
   still sit on the old.
2. "Re-wrap stored keys" moves every stored key to the latest version, without a patient's key ever
   leaving OpenBao; "Show master key status" shows the versions and how many stored keys sit on
   each.
3. `bao write transit/keys/<key>/config min_decryption_version=<new>` — only once nothing older
   remains. Retire too early and the next start refuses, naming the stored versions outside the
   decryptable range.

Both menu items work under the development master key too; it has one version, so there is never
anything to move.

## Logins and keyed pseudonyms

A patient can sign in through an identity provider. "Link login" stores which login belongs to which
patient, and "Sign in" finds the patient again. The login's issuer and subject are personal data that
the application must find again on every sign-in, so encrypting them with the patient's key does not
work: the key is per patient, and the patient is exactly what the lookup is for. Instead the login is
keyed by a pseudonym computed with `IPseudonymizer`, wired by `UseKeyedPseudonyms`, as decided in
[ADR 0032](../../../docs/architecture/0032-a-findable-identity-is-keyed-by-a-versioned-hmac-pseudonym.md):

- `Login` is an event-sourced aggregate keyed by that pseudonym, so a login is unique and found again
  with a single read; no event, stream id or backup holds the issuer or the subject.
- The purpose `LoginPseudonym.Purpose` keeps these pseudonyms apart from any other the application
  might compute from the same identity.
- The patient lists the pseudonyms of its logins, unencrypted, and uses that list only to remove them
  with it. Signing in never reads it.

A command handler writes one aggregate, and the login and the patient are two, so the policies in
`Application/Policies` carry each change across, as decided in
[ADR 0028](../../../docs/architecture/0028-domain-event-policies-turn-an-event-into-commands.md):

- `LoginLinked` lists the pseudonym on the patient, and `LoginUnlinked` takes it off again.
- `PatientErased` carries the patient's pseudonyms, and one `RemoveLogin` is sent for each. That is
  what removes the logins even after the patient's key is gone, including when an erasure is
  re-applied to a restored backup.
- Each command may run more than once, so listing a pseudonym already listed, taking off one that is
  not, removing a login already gone, or updating a patient that no longer exists all succeed without
  effect.

This makes the patient's list eventually consistent: it shows a new login only once the policy has
run. `LinkLogin` does not check that the patient exists, because that would read a second aggregate;
a real system takes the patient id from a step that already proved it. A login linked in the moment
its patient is erased is not listed in `PatientErased` and stays behind. It is repaired on read and
swept, as decided in
[ADR 0036](../../../docs/architecture/0036-a-mapping-left-behind-by-an-erasure-is-repaired-on-read-and-swept.md):

- `SignIn` asks `IDataSubjectKeyCheck` whether the login's patient still has a key. If not, it
  removes the login and succeeds with no patient in `SignInResponse`; the next sign-in finds no login.
- `OrphanedLoginSweep` lists every login stream and sends one `RemoveOrphanedLogin` per login, which
  removes it under the same check. A hosted service runs it every
  `CryptoShreddingApplication.DefaultOrphanedLoginSweepInterval`, which `StartAsync` lets you
  change, and "Remove orphaned logins" in the console menu runs it at once. The interval bounds how
  long a login that nobody signs in with outlives its patient.

The pseudonym secret ships fixed in `CryptoShreddingApplication.DefaultPseudonymSecret`, for the same
reason as the master key and with the same warning: whoever holds it can test any guessed login
against the store. The migration job is handed no pseudonym secret at all: it computes no pseudonym,
and `UseKeyedPseudonyms` checks the secrets only when a service starts, as decided in
[ADR 0050](../../../docs/architecture/0050-pseudonym-secrets-are-checked-when-the-host-starts.md).

### Replacing the secret

Start the application with a `PseudonymSecrets` that keeps the old secret under its version and makes
a new one current. `SignIn` looks the login up under the current secret first, then under the older
ones, and when it finds the login under an older one it moves it in the same unit of work: the old
`Login` is removed and a new one is added under the current pseudonym. The policies then replace the
pseudonym on the patient's list. `LinkLogin` checks every configured secret too, so a login linked
before the change cannot be linked a second time. Once every login has signed in again — or the
remaining ones were moved by a job of your own — drop the old secret.

## Running it

Prerequisites: refresh `C:\temp\thessera-local-feed`, have PostgreSQL and RabbitMQ available, and
optionally set `THESSERA_EXAMPLE_POSTGRES`, `THESSERA_EXAMPLE_RABBITMQ` and
`THESSERA_EXAMPLE_MASTER_KEY`; set the `THESSERA_EXAMPLE_OPENBAO*` variables to wrap the keys
through OpenBao instead. The key store's and the care context's databases are created on
startup if they are missing, so the PostgreSQL user needs the right to create one. Run with
`dotnet run --project Examples\Erasure\CryptoShredding` and test with
`dotnet test --project Examples\Erasure\CryptoShredding.Tests`.
