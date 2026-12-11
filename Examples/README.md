# Examples

These examples form an adoption ladder for Thessera.

- [DomainOnly](DomainOnly/README.md) is a plain console CRUD app with a hand-written domain object and an in-memory dictionary.
- [DomainApplication](DomainApplication/README.md) keeps the in-memory approach but adopts Thessera's application and domain contracts.
- [StateStored](StateStored/README.md) moves persistence to PostgreSQL through `GaWeCodes.Thessera.Persistence.EfCore.Postgres`.
- [EventSourced](EventSourced/README.md) swaps the state store for Marten-backed event sourcing, retires a stored event version that is upcast when read, and rebuilds its read model without downtime.
- [StateStoredWithMessaging](StateStoredWithMessaging/README.md) adds RabbitMQ publishing plus a background listener that writes `received-events.log`.
- [EventSourcedWithMessaging](EventSourcedWithMessaging/README.md) combines Marten event sourcing with the same RabbitMQ round-trip logging.

Beyond the ladder, [MixedPersistence/](MixedPersistence/) groups two examples that prove the
ladder's two store choices are no longer exclusive: one host runs a state-stored aggregate as its
main store and an event-sourced aggregate as an ancillary store side by side, as introduced in
[ADR 0016](../docs/architecture/0016-one-store-per-aggregate-not-per-host.md).

- [MixedPersistence](MixedPersistence/MixedPersistence/README.md) is the plain two-store host.
- [MixedPersistenceWithMessaging](MixedPersistence/MixedPersistenceWithMessaging/README.md) adds
  RabbitMQ publishing on top of the same two-store host, mirroring what tiers 5-6 add to tiers 3-4.

[Erasure/](Erasure/) groups the examples that erase a person's data for good, rather than marking
it deleted: an aggregate is removed through its repository, domain-event policies carry the
erasure from one aggregate to the others, and dead letters expire, as decided in
[ADR 0027](../docs/architecture/0027-an-aggregate-is-removed-through-its-repository.md),
[ADR 0028](../docs/architecture/0028-domain-event-policies-turn-an-event-into-commands.md) and
[ADR 0029](../docs/architecture/0029-dead-letters-expire.md). Where personal data has to live in
events or cross the broker, it is crypto-shredded instead, as decided in
[ADR 0031](../docs/architecture/0031-personal-data-in-events-is-crypto-shredded.md).

- [Erasure](Erasure/Erasure/README.md) erases a patient and its readings across the two stores of
  one host.
- [ErasureWithMessaging](Erasure/ErasureWithMessaging/README.md) carries the erasure over RabbitMQ
  to a second service, which erases its own copy.
- [CryptoShredding](Erasure/CryptoShredding/README.md) encrypts a patient's personal fields in its
  events and in the integration event a second service reads, and that service encrypts its
  state-stored copy under the same key; it forgets the patient by deleting the key, and removes the
  patient's stream again after a backup is restored. It also keys a patient's
  login by a keyed pseudonym
  ([ADR 0032](../docs/architecture/0032-a-findable-identity-is-keyed-by-a-versioned-hmac-pseudonym.md)),
  so the login is found again on every sign-in without being stored, and moves it to a new secret on
  sign-in. It optionally wraps the patients' keys through OpenBao instead of the built-in
  development master key, and then rotates the master key without the data ever being re-encrypted.

Every tier that defines a Thessera aggregate, including the MixedPersistence and Erasure examples, also
references `GaWeCodes.Thessera.Analyzers` as a `PrivateAssets="all"` build-time dependency - it turns
the most common misconfigurations (a missing `[AggregateName]` or `[EventName]`, a non-private
aggregate constructor, a non-internal child entity constructor, an aggregate- or entity-state that
names the wrong type as itself, a command handler that depends on more than one aggregate's
repository, and a command handler that bypasses the unit of work by injecting a raw
`DbContext`/`IDocumentSession` instead of `IRepository<,>`) into a compiler error instead of a
message the first affected host prints at boot, or in the state-naming case, instead of an
`InvalidCastException` on the first applied event. It applies regardless of which store or broker a
tier picks.

Every example that keeps its data in PostgreSQL starts the way a deployment would: a migration job
first, then the service. Both build the same Thessera composition. The job adds
`ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)` and `RunAsMaintenanceJob()`,
creates the example's own tables, and stops again. The service host keeps the default
`InfrastructureProvisioning.Never` and only checks what the job created, as decided in
[ADR 0049](../docs/architecture/0049-a-migration-job-runs-the-services-composition-as-a-maintenance-job.md).
In a deployment the two are separate processes, and the job runs once per release. The examples
start both in one process for convenience.

Tiers 3-6 and both MixedPersistence examples also show a read model kept apart from the write
store: list queries read a small in-memory read model, filled by an
`IReadModelRebuilder<TAggregate, TKey>` and its store's rebuild runner
(`StateStoredReadModelRebuildRunner<TContext>` or `EventSourcedReadModelRebuildRunner`). It is
rebuilt at startup, after every successful mutation and on demand from the console menu. The two
MixedPersistence examples rebuild one read model per aggregate, each through its own store's runner.
EventSourced rebuilds its read model without downtime instead: an
`IStagedReadModelRebuilder<TAggregate, TKey>` fills a shadow beside the live rows and swaps it in,
so a list query never sees a half-built model.
Erasure rebuilds both of its read models the same way, but at different moments. The patient list
is an EF Core table whose shadow `PostgresShadowTable<TContext, TReadModel>` fills and swaps in. The
migration job rebuilds it, so the table is current before the service starts and a service that is
already running keeps serving it meanwhile. The reading list lives in memory, so the service
rebuilds it when it starts. The menu rebuilds both on demand, and can hold the rebuild before the
swap to show the old list still served while the projections that arrive meanwhile are parked.
ErasureWithMessaging rebuilds its read models at
startup only; from then on its projections keep them current, erasures included. CryptoShredding
keeps no read model.

Build tiers 2-6, the MixedPersistence and the Erasure examples only after refreshing the local package feed:

```powershell
dotnet pack .\Thessera.slnx -c Release -o C:\temp\thessera-local-feed
```

Every Thessera package reference in tiers 2-6 is pinned to `$(ThesseraVersion)`, a single property
in [`Directory.Build.props`](Directory.Build.props). MinVer derives the version from the nearest
reachable Git tag, and that string changes on every commit once `HEAD` moves past a tag - so after
refreshing the feed, check the `.nupkg` file names it produced and update `ThesseraVersion` to
match if they differ. A stale value fails restore with `NU1102` once the feed no longer carries the
old version, rather than silently building against the wrong one.

Docker is required for tiers 3-6, the MixedPersistence and the Erasure examples because those
examples run against real PostgreSQL containers in tests, and tiers 5-6, MixedPersistenceWithMessaging,
ErasureWithMessaging and CryptoShredding also need RabbitMQ.
