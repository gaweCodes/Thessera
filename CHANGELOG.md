# Changelog

All notable changes to Thessera are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [2.0.0] - 2026-12-16

The second stable release. No code changed since `2.0.0-rc.5`; the public surface and the analyzer
rules of the prereleases are now promoted to the shipped files
([ADR 0025](docs/architecture/0025-a-stable-release-promotes-the-public-surface.md)). What 2.0
brings over 1.0 is summarized below, and the prerelease sections that follow give the details,
including the steps an upgrade needs.

- **Breaking, personal data and erasure.** `IDataSubjectEraser`, `IDataSubjectKeyCheck` and
  `DataSubjectErasedException` moved to `GaWeCodes.Thessera.Application.Privacy`; a command that
  writes personal data for an erased data subject ends in a `NotFound` failure instead of throwing.
  `UseGdpr` and `UseGdprReadOnly` take a factory for the `IMasterKey`, the key store keeps wrapped
  keys as text with the version of the master key, and a `[PersonalData]` property needs a setter.
- **Breaking, domain-event policies.** An EF Core host that registers a policy maps the
  processed-command table with `MapThesseraProcessedCommands()`, and Marten keeps its own in
  `thessera_marten_processed_commands`.
- **Master key.** The master key is an `IMasterKey` the host supplies and can rotate;
  `GaWeCodes.Thessera.Gdpr.OpenBao` keeps it in OpenBao Transit.
- **Retried policies.** A retried domain-event policy skips the commands that already committed.
- **Read models.** A read model can be rebuilt without downtime, into a shadow that is swapped in.
- **Migration jobs.** `RunAsMaintenanceJob()` runs the service's composition as a migration job, and
  `UseKeyedPseudonyms` checks its secrets when the host starts instead of when it is called.
- **Analyzer rules.** `THSS0011` fails the build when an aggregate raises an event its state has no
  `Apply` case for, and `THSS0012` warns on a policy whose constructor takes a dependency other than
  a logger.

## [2.0.0-rc.5] - 2026-12-11

### Fixed

- A migration job that calls `RunAsMaintenanceJob()` no longer needs the pseudonym secrets.
  `UseKeyedPseudonyms` now checks its version and secrets when the host starts instead of when it is
  called; a service with invalid ones still refuses to start, with the same exceptions, and a
  maintenance job skips the check. See
  [ADR 0050](docs/architecture/0050-pseudonym-secrets-are-checked-when-the-host-starts.md).
- A consumer that installs a package carrying Wolverine no longer gets `NU1608` at restore. The
  packages declared most of the Roslyn family at the pinned version but left
  `Microsoft.CodeAnalysis.Scripting` at the older version Wolverine asks for, whose exact
  dependencies then contradicted the rest of the family.

## [2.0.0-rc.4] - 2026-12-11

### Added

- `ThesseraOptions.RunAsMaintenanceJob()` runs the service's own composition as a migration job:
  combined with `ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)`, the host
  provisions the stores, the broker and the key store, processes no message and runs none of the
  service's background work. The service itself then keeps the default
  `InfrastructureProvisioning.Never`. See
  [ADR 0049](docs/architecture/0049-a-migration-job-runs-the-services-composition-as-a-maintenance-job.md).

### Fixed

- An EF Core state store with personal-data columns no longer builds a new EF Core internal service
  provider for every host. A process that starts many hosts, such as a test run, no longer stops on
  `ManyServiceProvidersCreatedWarning`.

## [2.0.0-rc.3] - 2026-12-10

### Added

- A read model can be rebuilt without downtime. Its rebuilder implements
  `IStagedReadModelRebuilder`, which builds the new state into a shadow, swaps it in and drops it;
  `EventSourcedReadModelRebuildRunner.RebuildWithoutDowntimeAsync` and
  `StateStoredReadModelRebuildRunner<TContext>.RebuildWithoutDowntimeAsync` drive it. While the
  shadow is built, the aggregate's projections are parked instead of applied, and the read model
  stays readable, but stale; after the swap the parked projections are applied in order. A durable
  marker with a lease lets another instance finish the clean-up of a rebuild whose instance stopped.
  See
  [ADR 0046](docs/architecture/0046-a-read-model-is-rebuilt-into-a-shadow-while-its-projections-are-parked.md).
- `IReadModelRebuildGate` is the seam that holds the marker and the parked projections, and
  `PostgresReadModelRebuildGate` in `GaWeCodes.Thessera.Npgsql` implements it in the schema
  `thessera_rebuilds` of the message-store database. Both PostgreSQL stores register it; an
  EF Core driver of your own returns one from `IEfCoreDatabaseDriver.CreateReadModelRebuildGate`.
  A host with a staged rebuilder checks or provisions the schema at start, and does not start
  without a gate.
- `PostgresShadowTable<TContext, TReadModel>` in `GaWeCodes.Thessera.Persistence.EfCore.Postgres`
  builds the shadow of an EF Core read-model table from the EF model: it creates the shadow table,
  writes rows by binary `COPY`, and swaps the tables by renaming them in one transaction. The
  swapped-in table keeps the live table's owner, privileges, comment, storage parameters, replica
  identity and unlogged persistence; a column the database generates is left to the database for a
  row holding its sentinel; a table whose structure or indexes changed during the rebuild is not
  swapped in; and a table with partitioning or inheritance, row-level security, triggers, rules,
  column privileges or a publication is refused before the rebuild starts. A rebuild logs each
  failed lease renewal and stops, the drain included, once its lease has run out or been taken over.
  See [ADR 0047](docs/architecture/0047-a-swapped-shadow-table-keeps-what-the-live-table-carried.md).
- A parked projection that fails after the swap for a reason other than a transient fault is
  dead-lettered and the drain goes on, instead of keeping the aggregate's read models stale until
  the projection is fixed. `IProjectionDeadLetterChannel` in `GaWeCodes.Thessera.Core` is the seam;
  the Wolverine runtime registers one that moves the projection to Wolverine's dead-letter storage
  under the event's id, where it can be replayed like a dead-lettered live projection. A host
  without a channel keeps stopping the drain. See
  [ADR 0048](docs/architecture/0048-a-held-back-projection-that-cannot-be-applied-is-dead-lettered.md).
- The EventSourced example rebuilds its read model without downtime: its rebuilder fills a shadow
  beside the live rows and swaps it in.
- The Erasure example rebuilds both read models without downtime. Its patient list is now an EF Core
  table rebuilt through `PostgresShadowTable`, and the console menu and a test hold the rebuild
  before the swap to show the old list still served, the projections parked, and their effect
  applied after the swap. The hold is a decorator around any staged rebuilder, so the example's
  rebuilders stay free of it.

### Changed

- **Breaking:** Marten keeps the commands a domain-event policy sent in
  `thessera_marten_processed_commands` instead of `thessera_processed_commands`, in every host. A
  host that selects both stores on one database, with a policy registered, no longer has EF Core
  and Marten claim the same table: Marten renamed the primary key of the table EF Core's migration
  had created, and EF Core's `CREATE TABLE` failed when Marten had provisioned first. The EF Core
  table keeps its name. On the first start after the upgrade a Marten host provisions the new table
  and no longer reads the old one, so a policy message retried across that deploy may run a
  Marten-routed command that already committed a second time; a Marten-only host may then drop
  `thessera_processed_commands`. A host that already ran both stores on one database restores the
  primary key EF Core's migrations expect with
  `alter table public.thessera_processed_commands rename constraint pkey_thessera_processed_commands_command_id to "PK_thessera_processed_commands";`
  if Marten renamed it. See
  [ADR 0045](docs/architecture/0045-each-store-keeps-its-processed-commands-in-a-table-of-its-own.md).
- **Breaking:** A `[PersonalData]` property needs a setter — an `init` accessor is enough. The
  state store no longer writes the decrypted value into the property's backing field by reflection;
  a host whose marked property has none refuses to start and names the property. See the amendment
  to [ADR 0038](docs/architecture/0038-personal-data-in-state-columns-is-crypto-shredded.md).
- A constructor parameter that carries the type and name of a `[PersonalData]` constructor
  parameter of another entity type, on an entity that maps no encrypted column for it, stops the
  host with an error naming the collision and both ways out, instead of binding silently and
  failing later.

### Fixed

- The EF Core and EF Core PostgreSQL READMEs show the
  `using GaWeCodes.Thessera.Persistence.EfCore.StateStored;` that `MapThesseraProcessedCommands()`
  needs.
- The Gdpr.OpenBao README no longer asks for `mlock`, which OpenBao removed in 2.0; it asks for a
  host whose swap is disabled or encrypted instead. Its backup advice names what unseals the
  snapshot under both the Shamir seal and an auto-unseal.
- The data subject whose personal fields are being serialized travels in an async-local scope
  instead of a thread-static one, so serialization that resumes on another thread, or two
  serializations interleaving on one thread, no longer encrypts under a missing or foreign subject.
- Each EF Core model keeps the registry of its `[PersonalData]` constructor parameters inside its
  own service provider instead of a process-wide one, so two contexts in one host no longer see
  each other's parameters.
- An assembly whose types cannot all be loaded fails the Gdpr contract check and the Testing
  package's convention checks with the missing package reference named, instead of surfacing a bare
  `ReflectionTypeLoadException`.

## [2.0.0-rc.2] - 2026-12-09

### Added

- The master key that wraps every data-subject key is an `IMasterKey` the host supplies, versioned
  so it can be rotated without touching a personal field. `DevelopmentMasterKey` holds a configured
  key in the `Development` environment only; `IDataSubjectKeyRewrapper` moves the stored keys to the
  master key's latest version; and at start a host refuses a master key that cannot unwrap the
  stored keys, or that no longer unwraps a version a stored key is wrapped under. See
  [ADR 0041](docs/architecture/0041-the-master-key-lives-in-a-kms-and-rotates-there.md).
- The new package `GaWeCodes.Thessera.Gdpr.OpenBao` keeps the master key in OpenBao Transit:
  OpenBao generates, unwraps and re-wraps every data-subject key over AppRole credentials, and the
  master key never leaves it. A host whose Transit key is not a derived `aes256-gcm96` key that
  cannot be exported, backed up in plaintext or deleted does not start. `OpenBaoTransitMasterKey`
  uses a client of its own, which times out after ten seconds and renews its connections every two
  minutes, or an injected `HttpClient` and `TimeProvider` for a host that manages its clients
  through `IHttpClientFactory`. Each token renewal spends one use of the secret id, which stays in
  process memory until the master key is disposed; disposing it zeroes the credentials.
- `PersistenceRegistrationContext.RegistersDomainEventPolicies` tells a persistence adapter whether
  the host registers a domain-event policy, so the adapter provisions its processed-command log
  only then.
- The CryptoShredding example optionally wraps the patients' keys through OpenBao instead of the
  built-in development master key: the operator provisions the Transit key and both AppRoles, the
  application receives nothing but the address, the key name and its credentials through
  `THESSERA_EXAMPLE_OPENBAO*` environment variables, and the console menu re-wraps the stored keys
  and shows where a rotation stands.
- Analyzer rule `THSS0011` fails the build when an aggregate or child entity raises a domain event
  that the root aggregate state's `Apply` has no case for. A catch-all does not count. An event
  that leaves the state unchanged on purpose gets an explicit `X => this` case, as the Erasure and
  CryptoShredding examples now have for their erase and unlink events. See
  [ADR 0043](docs/architecture/0043-an-analyzer-rule-requires-a-case-in-apply-for-every-raised-event.md).
- A retried domain-event policy skips the commands that already committed. Each command a policy
  decides gets an identity derived from the event, the policy, the command's type and its ordinal,
  and the store marks it processed in the command's own transaction through the new
  `IProcessedCommandLog`. Marten keeps the marks in a `thessera_processed_commands` table it
  provisions only when the host registers a policy; the Wolverine package purges the marks of such
  a host older than the dead-letter expiry plus a day. A skip is logged, recorded as a
  `thessera.policy_command.skipped` activity event and refreshes its mark, so the retention counts
  from the last arrival. See
  [ADR 0044](docs/architecture/0044-a-retried-policy-skips-the-commands-that-already-committed.md).
- Analyzer rule `THSS0012` warns on a domain-event policy whose constructor takes a dependency other
  than a logger: `Decide` has to decide the same commands, in the same order, from the same event on
  every retry, since a command is recognised as already committed by its position. See
  [ADR 0044](docs/architecture/0044-a-retried-policy-skips-the-commands-that-already-committed.md).
- A host that registers a domain-event policy refuses to start while a unit of work has no
  `IProcessedCommandLog` registered under the same key, so a consumer's own store cannot run
  policies without deduplication unnoticed.

### Changed

- **Breaking:** `UseGdpr` and `UseGdprReadOnly` take a factory for the `IMasterKey` instead of the
  master key as a string. In development, pass
  `services => new DevelopmentMasterKey(key, services.GetRequiredService<IHostEnvironment>())`;
  everywhere else an `OpenBaoTransitMasterKey` or an `IMasterKey` of your own.
  `DevelopmentMasterKey` refuses to be created outside the `Development` environment.
- **Breaking:** the key store keeps a wrapped key as text, together with the version of the master
  key it was wrapped under. A host whose key table still has the earlier layout does not start;
  recreate the `thessera_keys` schema, because keys wrapped in the earlier format cannot be read,
  and neither can the personal data encrypted under them.
- **Breaking:** an EF Core host that registers a domain-event policy refuses to start until its
  write context maps the processed-command table with `modelBuilder.MapThesseraProcessedCommands()`
  and a migration creates it.
- The guidance that a domain event carries identities, not personal data, is replaced: an
  aggregate's state changes only through its events, so personal data the state or a projection
  needs travels in the event and is marked `[PersonalData]`. The Domain, Application and Gdpr
  READMEs say so, and the Gdpr package is for every aggregate whose state is personal, not only an
  event-sourced one. See
  [ADR 0040](docs/architecture/0040-a-domain-event-carries-the-personal-data-its-state-needs.md).
- The read-model rebuild is documented as a maintenance operation: the Marten and EF Core READMEs
  and the XML documentation of both rebuild runners and `IReadModelRebuilder` say that a failed run
  leaves the read model partial until it is run again, and that nothing pauses the aggregate's
  commands and projections, so a rebuild runs only while they are stopped.
- No exception message of the Gdpr packages names a data subject any longer: a subject's id is
  pseudonymous, which still makes it personal data, and a message ends up in logs and traces that no
  erasure reaches.
- How the stored form of an encrypted field changes is documented: old forms are read forever, a
  new form is read one release before it is written, and every service that reads a form is updated
  before any service writes it. A data subject's key keeps one version for life; the master key is
  what rotates. The Gdpr README and the CryptoShredding example say so, and the example's tests show
  a form the release cannot read being refused. See
  [ADR 0042](docs/architecture/0042-an-encrypted-field-is-read-forever-and-written-only-once-every-reader-knows-it.md).

### Fixed

- An event whose applied state leaves the aggregate's identity empty no longer changes the
  aggregate: the `DomainValidationException` is now thrown before the state and the version are
  replaced, so state, version and `DomainEvents` stay as they were.
- A `LoadFromHistory` that throws — from the history or from applying one of its events — now
  leaves the event-sourced aggregate unchanged: the history is replayed into a local state that
  replaces the aggregate's only once every event has been applied, and the instance counts as
  loaded only then, so it can be loaded again.
- Reading a damaged encrypted field now always throws a `JsonException` naming the property that is
  missing or malformed, instead of an `InvalidOperationException`, a `KeyNotFoundException`, a
  `FormatException` or, for a truncated nonce or tag, a `CryptographicException`. A field in a form
  this release cannot read throws a `JsonException` that names the form and says every reader has to
  be updated before any service writes it. Ciphertext that fails authentication still throws a
  `CryptographicException`.

## [2.0.0-rc.1] - 2026-12-07

### Added

- A marked binary property is crypto-shredded: `ReadOnlyMemory<byte>` in an event or a message,
  `byte[]` in a state-stored aggregate's column. Binary data grows by about 1.8 times, so a large
  binary belongs outside, with only its reference marked. See
  [ADR 0039](docs/architecture/0039-an-erased-data-subject-is-an-expected-failure.md).

### Changed

- **Breaking:** `IDataSubjectEraser`, `IDataSubjectKeyCheck` and `DataSubjectErasedException` moved
  from `GaWeCodes.Thessera.Gdpr` to `GaWeCodes.Thessera.Application.Privacy`, so a handler forgets a
  person without depending on cryptography. Replace the `using GaWeCodes.Thessera.Gdpr;` of such a
  handler with `using GaWeCodes.Thessera.Application.Privacy;`.
- **Breaking:** a command that writes personal data for an erased data subject no longer throws
  `DataSubjectErasedException`; it ends in a `NotFound` failure with the code
  `DataSubjectErasedException.FailureCode`, `gdpr.data_subject_erased`, also when the key is refused
  at commit. Its message is a fixed text that names no subject. A policy does not retry a command
  that ends only in this failure. See
  [ADR 0039](docs/architecture/0039-an-erased-data-subject-is-an-expected-failure.md).

### Fixed

- A personal `byte[]` in a state-stored aggregate that was changed inside the array is now
  encrypted anew at commit, instead of being taken as unchanged.

## [1.0.0] - 2026-12-07

The first stable release. From here on the public surface of every package is a promise kept under
semantic versioning: an addition needs a new minor version, a removal or a changed signature a new
major one, and so does a new analyzer rule of severity `Error`. See
[ADR 0025](docs/architecture/0025-a-stable-release-promotes-the-public-surface.md). Since
`1.0.0-rc.3` only the minimum dependency versions moved; what 1.0 brings is summarized below, and
the prerelease sections that follow give the details.

- **Domain model.** `GaWeCodes.Thessera.Domain` provides aggregates, child entities, domain events,
  typed keys and rules on the BCL alone. A retired domain event names its successor and is upcast
  whenever it is read.
- **Application contracts.** `GaWeCodes.Thessera.Application` defines commands, queries,
  repositories, integration events and `Result`/`Failure`, with no runtime. A command commits
  through the repository of exactly one aggregate in one unit of work; a domain-event policy turns
  an event into the commands that follow from it.
- **One model, two stores.** An aggregate is kept as state in PostgreSQL through EF Core
  (`GaWeCodes.Thessera.Persistence.EfCore.Postgres`) or as an event stream through Marten
  (`GaWeCodes.Thessera.Persistence.Marten`). The choice is made per aggregate, so one host can mix
  both. Read models rebuild from either store, and an aggregate is removed through its repository
  on both.
- **Runtime and messaging.** `GaWeCodes.Thessera.Wolverine` owns the outbox, so an event leaves the
  service only when the commit that raised it succeeded. `GaWeCodes.Thessera.Messaging.RabbitMq`
  carries integration events between services; dead letters land in the message store and expire.
- **Personal data.** `GaWeCodes.Thessera.Gdpr` crypto-shreds personal fields in events, messages
  and state columns under a key per data subject, so erasing the subject shreds every copy, backups
  included. Keyed pseudonyms keep an identity findable without storing it.
- **Conventions enforced early.** Startup checks refuse a misconfigured host,
  `GaWeCodes.Thessera.Testing` verifies the conventions in a test, and the analyzer rules in
  `GaWeCodes.Thessera.Analyzers` fail the build before either runs.
- **Examples.** The [`Examples/`](Examples/README.md) adoption ladder climbs from a domain-only
  model to mixed persistence, messaging and erasure.

### Changed

- The minimum versions of the dependencies our packages bring are raised: Marten to 9.64.0 and
  WolverineFx to 6.67.0. Every upper bound is unchanged, so the family stays on Marten 9 and
  Wolverine 6. A host that pins an older version of one of these gets a restore error (`NU1605`)
  until it raises that pin.

## [1.0.0-rc.3] - 2026-12-06

### Added

- `GaWeCodes.Thessera.Gdpr` crypto-shreds the `[PersonalData]` properties of a state-stored
  aggregate in its EF Core columns, under the key of the state's `[DataSubject]`. A marked column
  holds the encrypted field as text, is encrypted at commit only when its value changed, and loads
  as its fallback once the subject is erased, so the erase command can still remove the row. A
  marked property that is part of a key, an index or the concurrency token, or that sits in a
  complex type, stops the host at start. An owned type's marked property is encrypted under its own
  `[DataSubject]` or else the one of the type holding it. Plaintext written before the package was
  wired is encrypted by any commit of its aggregate, and `PersonalDataBackfillRunner<TContext>`
  encrypts the rows nothing writes; on the owning service, plaintext of an erased subject is
  overwritten so it reads as erased, while a host wired with `UseGdprReadOnly` leaves it to its own
  erasure. Core gains the seam `IPersonalDataProtector`, which
  `GaWeCodes.Thessera.Persistence.EfCore` applies, so the Gdpr package references no store. See
  [ADR 0038](docs/architecture/0038-personal-data-in-state-columns-is-crypto-shredded.md) (#37).
- The Gdpr README documents that a host wired with `UseGdprReadOnly` may encrypt personal fields of
  its own events and messages with a key the owning service already created, and that it cannot
  write personal data for a subject without one.
- [ADR 0035](docs/architecture/0035-a-removal-event-may-carry-the-pseudonyms-it-removes.md) records
  that a removal event may list the pseudonyms it removes unencrypted, and what bounds that
  exception.
- `IDataSubjectKeyCheck` in the Gdpr package answers whether a data subject still has a key, on
  owning and read-only hosts, asking the key store without the cache.
  [ADR 0036](docs/architecture/0036-a-mapping-left-behind-by-an-erasure-is-repaired-on-read-and-swept.md)
  records how a mapping an erasure did not reach is repaired on read and swept with it; the
  CryptoShredding example does both for its logins.
- `IDataSubjectKeyReader.FindKeyAsync`, a default interface member that calls `FindKey` and that the
  PostgreSQL key store implements with an asynchronous query. `IDataSubjectKeyCheck` uses it, so it
  no longer blocks on the key store. A custom key reader keeps working unchanged. See
  [ADR 0037](docs/architecture/0037-a-key-reader-finds-a-key-asynchronously.md).
- `IPseudonymizer` and `Pseudonym` in `GaWeCodes.Thessera.Application.Privacy`, implemented by
  `UseKeyedPseudonyms` in `GaWeCodes.Thessera.Gdpr`: a keyed HMAC-SHA256 pseudonym of an identity,
  for a key that must stay findable without the identity reaching the stores, the messages or the
  backups. A pseudonym persists as `<version>:<hash>`; several secret versions can be configured,
  and `ComputeUnderEverySecret` lets a consumer find and re-key what an older secret produced. See
  [ADR 0032](docs/architecture/0032-a-findable-identity-is-keyed-by-a-versioned-hmac-pseudonym.md).
- The Application README documents how a command handler reads a value another aggregate owns:
  from a read model, through a narrow read-only interface injected beside its one repository, for
  input that may be briefly stale — not through `ISender`. See
  [ADR 0033](docs/architecture/0033-a-command-handler-may-read-a-read-model-for-input.md).
- A Roslyn analyzer rule, `THSS0010`, in `GaWeCodes.Thessera.Analyzers`: fails the build for a
  command handler whose constructor injects `ISender`, `IServiceProvider` or `IServiceScopeFactory`.
  A command sent from inside a handler commits the outer command's unit of work early; the other two
  reach the same sender, or a second transaction. A handler that injects one of them no longer
  builds. See
  [ADR 0034](docs/architecture/0034-an-analyzer-rule-refuses-a-command-handler-a-way-to-dispatch.md).
- The CryptoShredding example links a patient's login, keyed by a pseudonym, and removes it with the
  patient through domain-event policies.
- The CryptoShredding example's care context encrypts the patient's name in its state-stored care
  plan under the patient's key, skips a patient whose key is already gone, and encrypts plaintext
  care plans with the backfill.

## [1.0.0-rc.2] - 2026-12-02

### Added

- `IRepository<TAggregate, TKey>.RemoveAsync` erases an aggregate in the next commit: the EF Core
  state store deletes its state row and, by cascade, its child entities; Marten tombstones its
  whole stream. The aggregate must first raise an event that announces the removal — without one
  `RemoveAsync` throws — and that event reaches the outbox like any other. A store implementation
  writes against the new `AggregateTracker<TEntry>.MarkRemoved` and `IsRemoved`. See
  [ADR 0027](docs/architecture/0027-an-aggregate-is-removed-through-its-repository.md).
- `IDomainEventPolicy<TDomainEvent>` reacts to a domain event by deciding which commands follow from
  it. Policies are discovered by `AddHandlersFrom`, run on a durable local queue of their own,
  `thessera-policies`, partitioned like the others, and every decided command is sent through
  `ISender` from a DI scope — and so a unit of work — of its own. Only the event is persisted; a
  retry decides and sends every command again, so they must be idempotent. See
  [ADR 0028](docs/architecture/0028-domain-event-policies-turn-an-event-into-commands.md).
- `Examples/Erasure`, showing how a person's data is erased for good. `Erasure` erases a
  state-stored patient and, through a policy, its event-sourced readings in one host.
  `ErasureWithMessaging` carries the erasure over RabbitMQ to a separate care service, which erases
  its own copy; its integration events carry the patient's id only.
- `GaWeCodes.Thessera.Gdpr`, a new package that crypto-shreds personal data that has to live in
  events. A property marked `[PersonalData]` — with `[DataSubject]` naming whose data it is — is
  encrypted with a key per data subject wherever the Marten event store and Wolverine's message
  storage persist a payload, integration events included. `UseGdpr` makes a host the owner of its
  subjects' keys, kept in a PostgreSQL database of their own and wrapped under a master key;
  `IDataSubjectEraser` deletes a subject's key, writes a tombstone and sends the erase command the
  consumer registered, and every start re-sends it for each tombstone within retention.
  `UseGdprReadOnly` lets a receiving service read the owner's keys. A shredded field reads as its
  declared fallback, so streams stay rehydratable. Writing personal data for an erased subject
  throws `DataSubjectErasedException`, an `InvalidOperationException`, and an integration event not
  yet sent when its subject is erased is dropped rather than sent. See
  [ADR 0031](docs/architecture/0031-personal-data-in-events-is-crypto-shredded.md).
- `Examples/Erasure/CryptoShredding`, showing the Gdpr package end to end: an event-sourced patient
  whose personal fields are encrypted, a care service that reads the encrypted name over RabbitMQ
  with the owner's keys, forgetting a patient by deleting the key — also before its registration
  was sent — and a restored backup that reads as fallbacks, refuses new personal data and is
  removed again at the next start.
- `PersonalDataAttribute` and `DataSubjectAttribute` in `GaWeCodes.Thessera.Domain.Privacy`, so a
  domain marks its personal fields without depending on cryptography.
- `ThesseraOptions.UseFeature(IFeatureAdapter)` lets a package add a cross-cutting feature through
  `FeatureRegistrationContext`, and `IJsonSerializationContributor` lets it adjust the JSON options
  that domain-event envelopes, the Marten event store and Wolverine's message storage share.

### Changed

- **Breaking:** `IRepository<TAggregate, TKey>` gains `RemoveAsync`. A consumer that implements the
  interface itself, typically an in-memory fake for tests, has to add it before it compiles again.
- With a store selected, dead letters now expire after 30 days instead of being kept forever, since
  a dead-lettered envelope carries the full payload of its event. A host changes the retention, or
  turns expiry off, through `CustomizeWolverine` with
  `Durability.DeadLetterQueueExpiration` and `DeadLetterQueueExpirationEnabled`. Messages
  dead-lettered before the upgrade keep no expiry. See
  [ADR 0029](docs/architecture/0029-dead-letters-expire.md).
- **Breaking:** a subscriber queue declared by `SubscribeToIntegrationEvents` now dead-letters into
  Wolverine's message storage instead of RabbitMQ's `wolverine-dead-letter-queue`, so expiry and the
  `thessera-dead-letters` health check reach it. The queue is declared without
  `x-dead-letter-exchange`, which RabbitMQ refuses for a queue `1.0.0-rc.1` already declared: drain
  and delete each subscriber queue once before upgrading. See
  [ADR 0030](docs/architecture/0030-integration-events-dead-letter-into-the-message-store.md).

### Fixed

- The `MixedPersistence` examples carry working default connection strings again.

## [1.0.0-rc.1] - 2026-11-27

### Added

- A retired domain event can now declare its successor by implementing
  `IRetiredDomainEvent<TSuccessor>`. Every stored occurrence is read as the successor — through
  `DomainEventEnvelopeSerializer.Unwrap` on both stores, and on Marten replay and read-model rebuild —
  following a chain to its current version, so `Apply`, projection handlers and integration-event
  mappers no longer need to handle old versions. `DomainEventTypeRegistry.Upcast` is public. The
  catalogue refuses at startup a successor that is not registered, more than one successor and a
  cycle; `RaiseEvent` throws for a retired event, and the new analyzer rule `THSS0009` makes that a
  build error. `PersistedSchema` renders the successor as a `=> <event name>` line. See
  [ADR 0022](docs/architecture/0022-retired-domain-events-are-upcast-when-read.md).

### Changed

- The EF Core state store now refuses to start when an aggregate state's `Version` is not mapped as
  the concurrency token (`IsConcurrencyToken()`). Until now the optimistic-concurrency guard existed
  only if the consumer remembered to configure it; without it, the later of two concurrent writers
  silently overwrote the earlier one instead of failing with `persistence.concurrency_conflict`. A
  host that already maps the token is unaffected. See
  [ADR 0019](docs/architecture/0019-version-must-be-the-concurrency-token.md).
- `THSS0003` and `AggregateConventions.Verify` now reject an aggregate's parameterless constructor
  unless it is `private`. Until now only a `public` one was rejected, so an `internal` or
  `protected` constructor let code outside the aggregate bypass its factory method. An aggregate
  that declares anything other than `private` now fails the build and the convention test; making
  the constructor `private` is the whole fix. See
  [ADR 0020](docs/architecture/0020-aggregate-parameterless-constructor-must-be-private.md).
- The minimum versions of the dependencies our packages bring are raised: Marten to 9.63.0,
  WolverineFx to 6.65.1, EF Core and the `Microsoft.Extensions.*` packages to 10.0.15, Npgsql and
  its EF Core provider to 10.0.4, and RabbitMQ.Client to 7.3.0. Every upper bound is unchanged, so
  the family stays on .NET 10, Marten 9 and Wolverine 6. A host that pins an older version of one of
  these gets a restore error (`NU1605`) until it raises that pin.

### Fixed

- The analyzers in `GaWeCodes.Thessera.Analyzers` now resolve each Thessera, EF Core and Marten type
  from the assembly it belongs to. Until now a same-named type in another referenced assembly could
  make a rule check against the wrong type, or find none and stay silent. That happened for
  example when Thessera was referenced through an `extern alias`.

## [1.0.0-preview.4] - 2026-09-04

### Added

- A host may now select more than one persistence store: a call to `UseEfCoreStateStore` or
  `UseMartenEventStore` with a `forAggregates` list claims those aggregates for that store, leaving
  the store called without a list as the host's main store, owning every aggregate no other store
  claims. This is what lets a single host keep one aggregate event-sourced and another state-stored,
  narrowing the restriction from "one store per host" to "one store per aggregate" — see
  [ADR 0016](docs/architecture/0016-one-store-per-aggregate-not-per-host.md). With more than one
  store selected, a command handler registered through a factory delegate (for example
  `AddScoped<TContract>(sp => ...)`) now fails the host at startup instead of being silently routed
  incorrectly — routing needs the handler's concrete type, which a factory does not expose without
  running it.
- A seventh Roslyn analyzer, `THSS0007`, in `GaWeCodes.Thessera.Analyzers`: flags a command handler
  whose constructor injects `IRepository<TAggregate, TKey>` for more than one distinct aggregate —
  the compile-time twin of the rule that a command commits through exactly one store.
- An eighth Roslyn analyzer, `THSS0008`, in `GaWeCodes.Thessera.Analyzers`: flags a command handler
  whose constructor injects an EF Core `DbContext`-derived type or a Marten `IDocumentSession`
  directly, instead of only `IRepository<TAggregate, TKey>`. Doing so lets a handler call
  `SaveChangesAsync` itself, splitting the unit of work's one commit into two and risking a change
  that is durable while its domain event is never published — the same guarantee
  `NoPublishOnFailedCommitTests` proves holds when the pipeline's own commit is the only one that
  ever runs. See [ADR 0018](docs/architecture/0018-analyzer-catches-unit-of-work-bypass.md).
- `Examples/MixedPersistence`, proving the above: one host, an event-sourced `Reading` on
  `GaWeCodes.Thessera.Persistence.Marten` (ancillary) alongside a state-stored `Account` on
  `GaWeCodes.Thessera.Persistence.EfCore.Postgres` (main), against the same PostgreSQL database.
- `Examples/MixedPersistence/MixedPersistenceWithMessaging`, next to the plain mixed-persistence
  example, adds RabbitMQ publishing on top of the same two-store host: every domain event either
  aggregate raises is mapped to an integration event and published under one shared context name,
  and tests prove a failed commit on one aggregate's store never publishes that aggregate's event
  while leaving the other aggregate's independent publishing unaffected. The two examples now live
  under `Examples/MixedPersistence/` as siblings, each with its own `.Tests` project.
- `NoPublishOnFailedCommitTests`, proving for both stores that a command whose commit fails (loses a
  concurrency race) never publishes that command's domain event — the unit of work's one-transaction
  guarantee held empirically, not just by reading `CommitAsync`.
- All `Examples/` projects that persist through a store (tiers 3-6 and both `MixedPersistence`
  examples) now demonstrate the read-model-rebuild feature: each list query reads
  a small in-memory read model instead of the write store directly, kept in sync by an
  `IReadModelRebuilder<TAggregate, TKey>` and its store's rebuild runner
  (`StateStoredReadModelRebuildRunner<TContext>` or `EventSourcedReadModelRebuildRunner`), rebuilt
  once at startup, again after every successful mutation, and on demand from the console menu. The
  two `MixedPersistence` examples rebuild one read model per aggregate, using each aggregate's own
  runner in the same host.

### Changed

- `Result<TResult>.Success(...)` and `Result<TResult>.Failed(...)` are no longer public; call
  `Result.Success<TResult>(...)` and the new `Result.Failed<TResult>(...)` instead. This removes the
  last suppressed `CA1000` (static members on a generic type) from the package — the non-generic
  `Result` was already the documented entry point for `Success`, and now is for `Failed` too.
- `Result.FromFailure(Failure)` and `Failure.ToResult<TResult>()` are new named alternates for the
  implicit conversions from a `Failure` into a `Result` or `Result<TResult>`. This removes the
  solution-wide `CA2225` suppression; the one implicit conversion that genuinely has no sensible
  named alternate — a bare value into `Result<TResult>` — now carries its own justified,
  member-scoped suppression instead of a blanket one.
- `THSS0004` and the runtime check behind it, `AggregateConventions.Verify`, now flag a child entity
  constructor with any broader-than-internal visibility — `protected` and `protected internal`
  included — instead of only `public`. Either was already reachable from outside the aggregate root,
  which is what the rule exists to prevent.
- `Failure.Target` and `RuleViolation.Target` reject an empty or whitespace-only value; only `null`
  or a real field name are accepted now. `Result.Failed(...)` and `Result<TResult>` reject a
  `failures` list that contains a `null` entry, and the exception types built from a violation list
  now copy it instead of holding the caller's own list, so a caller cannot mutate an already-thrown
  exception's violations afterwards.
- `AggregateRoot<TKey, TState>.Restore` now throws `InvalidOperationException` if the aggregate
  already has uncommitted domain events, instead of silently replacing the state those events were
  raised against. Restore into a fresh, empty hull instead.
- `RequestPipeline<TResponse>.NextAsync` now throws `InvalidOperationException` if called a second
  time on the same pipeline instance, instead of silently running the handler again.

### Fixed

- Two persistence adapters registered on the same host no longer conflict at startup. Both adapters
  called `DeadLetterHealthCheckRegistration.Register` unconditionally, registering the
  `thessera-dead-letters` health check twice; the second call is now a no-op once the check is
  already registered. Separately, `GaWeCodes.Thessera.Persistence.EfCore`'s outbox wiring and
  `GaWeCodes.Thessera.Persistence.Marten`'s both unconditionally claimed Wolverine's single Main
  message-store slot; an EF Core store now self-selects Main or Ancillary depending on whether
  Marten (which cannot be anything but Main) is also present, enrolling itself against its own
  write context and a derived schema when it is not — see
  [ADR 0017](docs/architecture/0017-wolverine-main-ancillary-message-store.md). Both bugs were only
  reachable once a host actually selected two persistence stores at once, which
  `Examples/MixedPersistence` is the first test in this repository to do.
- `PostgresDatabaseDriver`'s ancillary-store schema name is now sanitized to lower-case ASCII,
  deterministically truncated with a content hash once it would exceed PostgreSQL's 63-character
  identifier limit, and derived from the enrolled context's full name rather than its bare type name
  — two ancillary contexts of the same name in different namespaces no longer collide on one schema.

## [1.0.0-preview.3] - 2026-09-02

### Added

- A new package, `GaWeCodes.Thessera.Analyzers`: six Roslyn analyzers (`THSS0001`–`THSS0006`) that
  catch a missing `[AggregateName]`, a missing `[EventName]`, an aggregate whose parameterless
  constructor is absent or public, a child entity with a public constructor, and an aggregate- or
  entity-state that names the wrong type as itself at build time — the compile-time twin of checks
  `GaWeCodes.Thessera.Testing` and the runtime otherwise perform only in a test or at host startup.
  Ships no runtime code; reference it from every host regardless of store choice.
- A second `.github/dependabot.yml` entry for `Examples/`, so the third-party package pins there
  (Entity Framework Core, Marten, `Microsoft.Extensions.Hosting`, RabbitMQ.Client) are kept current
  the same way the main solution's are, instead of drifting unnoticed because no CI workflow ever
  builds `Examples.slnx`. The `GaWeCodes.Thessera.*` family is excluded from it: its version is
  centralized instead (see below), not tracked by Dependabot.

### Changed

- Every `Examples/*.csproj` now pins its `GaWeCodes.Thessera.*` package references to a single
  `$(ThesseraVersion)` property in `Examples/Directory.Build.props`, instead of repeating the same
  version string in each project file. `Examples/README.md` documents the one-line refresh after a local
  `dotnet pack`.

### Fixed

- Stale third-party lower bounds in `Examples/StateStored`, `EventSourced`,
  `StateStoredWithMessaging` and `EventSourcedWithMessaging`: `Microsoft.EntityFrameworkCore` and
  `Microsoft.Extensions.Hosting` still pinned `10.0.10`, and `Marten` still pinned `9.22.5`, below
  what the packed `GaWeCodes.Thessera.*` packages now require after the `1.0.0-preview.2` dependency
  bump. A clean restore against a freshly packed local feed failed with `NU1605` until these were
  raised to match `Directory.Packages.props`.

## [1.0.0-preview.2] - 2026-09-02

No public API changed in this release: every `PublicAPI.Shipped.txt` is untouched. What changed is
what ships alongside it — the documentation inside the packages, the messages a misconfigured host
prints at startup, and the lower bounds of the dependencies the packages declare.

### Added

- A `docs/` directory for maintainer documentation: a glossary that fixes the vocabulary shared by
  the package READMEs, the error messages and the XML documentation; architecture decision records
  for the decisions behind the design and behind the way the repository is kept honest, which until
  now were stated as fact or as bare rules with no reasoning attached; and a cross-package overview
  of how the packages stack and how a command travels from `ISender` to the broker, which no
  single package README could own.
- XML documentation on the public surface of all packages, so that IntelliSense answers what a
  member does, what its arguments have to satisfy and what it throws — including the constraints
  that previously lived only in the READMEs, such as which key value types a stream key accepts and
  why the others are refused. `CS1591` is no longer relaxed anywhere, so an undocumented public
  member is a build error and the documentation cannot fall behind the code.
- `Persistence.Marten`'s README now documents what its startup checks verify (aggregate-style match,
  schema-provisioning conditions) and lists the failures it returns as a `Result` instead of an
  exception, matching the equivalent sections already present in the state-store README.

### Changed

- The lower bound of several declared dependencies moved up: Entity Framework Core and the
  `Microsoft.Extensions.*` packages to 10.0.11, and Wolverine to 6.32.0. The upper bounds are
  unchanged, so a consuming host that already resolves a newer patch is unaffected.
- The package READMEs now describe dependency pins and file counts rather than quoting them, so
  they cannot go stale on the next version bump.
- One wording for one idea across the family: the switch between the two store choices is described
  as "state store and event store" everywhere, instead of pairing a component with a data shape.
  The identity that addresses a stream is called the stream key throughout.

### Fixed

- Corrupted em dashes in the startup-check error messages of `Core`, `Wolverine` and
  `Messaging.RabbitMq`, which reached operators as mojibake.
- A stale product name in the Wolverine runtime check, which spoke of "Building Block" capabilities.
- Several factual errors in the package READMEs: outdated dependency version ranges, outdated file
  and line counts, a claim that the runtime verifies aggregate conventions at startup when most of
  them are enforced elsewhere or not at all, a claim that an event-sourced aggregate on a state
  store is only a warning when it is refused, and a reference to a SQL Server adapter that does not
  exist.
- A claim in `Wolverine`'s README that its seven-day idempotency window applies regardless of
  configuration, when only the retry policy does; the idempotency window runs only once a store is
  selected.
- A claim in `Messaging.RabbitMq`'s README that leaving the package out means no dead-letter
  assumptions. The dead-letter health check is registered by whichever store is selected, not by the
  transport, so it keeps running with or without this package.
- A claim in `Testing`'s XML documentation that the runtime always checks an aggregate's
  parameterless constructor at startup. That check runs only for a host that selected a persistence
  strategy; a host on `UseNoPersistence()` never gets it.
- The entry below claiming XML documentation for `1.0.0-preview.1`. That release generated
  documentation files but left them empty, so the claim was untrue; it has been corrected in place
  and the documentation itself arrives with this release.

## [1.0.0-preview.1] - 2026-08-28

### Added

- Initial implementation of the Thessera package family.
- Domain abstractions for aggregates, entities, domain events, typed keys, and business rules.
- CQRS abstractions and integration-event contracts.
- `Result` and `Failure` types for application-level outcomes.
- Application composition and dispatching.
- Projection support and startup validation.
- Wolverine-based messaging runtime with outbox support.
- Entity Framework Core persistence support.
- Marten-based event-sourced persistence.
- PostgreSQL support and database-specific error translation.
- Optional RabbitMQ transport for integration events.
- Testing utilities and convention checks.
- Symbol packages (`snupkg`) and SourceLink for all packages.

### Changed

- The package family uses a shared version across all Thessera packages.
- The domain model is designed to run with either Entity Framework Core or Marten persistence.

### Security

- No `InternalsVisibleTo` is used by any package.

[Unreleased]: https://github.com/GaWeCodes/Thessera/compare/v2.0.0...main
[2.0.0]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0...v2.0.0
[2.0.0-rc.5]: https://github.com/GaWeCodes/Thessera/compare/v2.0.0-rc.4...v2.0.0-rc.5
[2.0.0-rc.4]: https://github.com/GaWeCodes/Thessera/compare/v2.0.0-rc.3...v2.0.0-rc.4
[2.0.0-rc.3]: https://github.com/GaWeCodes/Thessera/compare/v2.0.0-rc.2...v2.0.0-rc.3
[2.0.0-rc.2]: https://github.com/GaWeCodes/Thessera/compare/v2.0.0-rc.1...v2.0.0-rc.2
[2.0.0-rc.1]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0...v2.0.0-rc.1
[1.0.0]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0-rc.3...v1.0.0
[1.0.0-rc.3]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0-rc.2...v1.0.0-rc.3
[1.0.0-rc.2]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0-rc.1...v1.0.0-rc.2
[1.0.0-rc.1]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0-preview.4...v1.0.0-rc.1
[1.0.0-preview.4]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0-preview.3...v1.0.0-preview.4
[1.0.0-preview.3]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0-preview.2...v1.0.0-preview.3
[1.0.0-preview.2]: https://github.com/GaWeCodes/Thessera/compare/v1.0.0-preview.1...v1.0.0-preview.2
[1.0.0-preview.1]: https://github.com/GaWeCodes/Thessera/commits/v1.0.0-preview.1
