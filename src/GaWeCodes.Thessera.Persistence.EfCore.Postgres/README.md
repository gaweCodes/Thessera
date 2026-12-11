# GaWeCodes.Thessera.Persistence.EfCore.Postgres

Stores Thessera aggregates as **state** in PostgreSQL, through EF Core, with the domain events going
into a transactional outbox in the same commit. This is **one of the family's two store choices**;
the other is `GaWeCodes.Thessera.Persistence.Marten`, which stores the same aggregates as an event
stream. A host picks one store per *aggregate*, not per host — this package exposes a single entry
point, `UseEfCoreStateStore<TContext>(connectionString, configureContext, forAggregates)`, and
brings the rest of the family with it.

**Why not just Wolverine?** Wolverine already gives you the outbox and the EF Core integration, and
this package uses both — openly, by name, in its dependency list. What it adds is the half Wolverine
has no opinion about: an aggregate whose state is an immutable record, reconciled into EF Core's
change tracker across children and grandchildren; typed identifiers mapped to bare column values; an
optimistic-concurrency version; and domain events that leave under stable, persisted names. And the
model stays portable: an aggregate written against `EventSourcedAggregateRoot` runs on *this* store
as well — add `WithoutEventHistory()` and you keep the state without the stream — so moving a
context between the two store choices is a change of wiring, not a rewrite of the domain.

## When you need this package

- Your bounded context keeps the **current state** of its aggregates in PostgreSQL and you want
  EF Core for it.
- You want domain events published reliably, in the same transaction that writes the state.
- You want the read-model rebuild runner for state-stored contexts, with or without downtime.

## When you don't

- Your context should keep the **history**, not just the state. Use
  `GaWeCodes.Thessera.Persistence.Marten` instead. This can run alongside this package in the same
  host for a *different* aggregate — see "Mixing this store with the event store" below — but never
  for the same aggregate: a commit cannot span two stores.
- You need EF Core on a database other than PostgreSQL. Reference
  `GaWeCodes.Thessera.Persistence.EfCore` and implement `IEfCoreDatabaseDriver` — the whole
  Postgres-specific part of this package is a driver and the extension method that selects it.
- You want no persistence at all. `GaWeCodes.Thessera.Core` with `UseNoPersistence()` covers it.

## Install

```bash
dotnet add package GaWeCodes.Thessera.Persistence.EfCore.Postgres
```

Requires .NET 10 (`net10.0`) and PostgreSQL. Brings `GaWeCodes.Thessera.Persistence.EfCore`,
`GaWeCodes.Thessera.Npgsql`, `GaWeCodes.Thessera.Core`, `GaWeCodes.Thessera.Wolverine`,
`Microsoft.EntityFrameworkCore`, `Npgsql.EntityFrameworkCore.PostgreSQL` and `WolverineFx.Postgresql`.

## Getting started

### 1. Map the aggregate state, not the aggregate

EF Core sees the state record. Call `ApplyEntityKeyConversions()` last, so typed identifiers persist
as their bare value, and map `Version` as the concurrency token — the host refuses to start if it is
not, because without it a concurrent write is silently overwritten instead of failing as a conflict.

```csharp
using GaWeCodes.Thessera.Persistence.EfCore;
using GaWeCodes.Thessera.Persistence.EfCore.StateStored;
using Microsoft.EntityFrameworkCore;

public sealed class ReadingWriteDbContext(DbContextOptions<ReadingWriteDbContext> options) : DbContext(options)
{
    public DbSet<ReadingState> Readings => Set<ReadingState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ReadingState>(entity =>
        {
            entity.ToTable("readings");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).HasColumnName("id");
            entity.Property(state => state.Value).HasColumnName("value");
            entity.Property(state => state.Version).HasColumnName("version").IsConcurrencyToken();

            // Child collections are owned types, keyed by the child's own typed key.
            entity.OwnsMany(state => state.Samples, samples =>
            {
                samples.ToTable("reading_samples");
                samples.WithOwner().HasForeignKey("reading_id");
                samples.HasKey(sample => sample.Id);
            });
        });

        modelBuilder.MapThesseraProcessedCommands();
        modelBuilder.ApplyEntityKeyConversions();
    }
}
```

`MapThesseraProcessedCommands()` maps the table in which the store marks the commands a
domain-event policy sent, so a retried policy skips those that already committed
([ADR 0044](../../docs/architecture/0044-a-retried-policy-skips-the-commands-that-already-committed.md)).
A host that registers a policy refuses to start without it; a host without policies may leave it out.

### 2. Select the store

```csharp
using GaWeCodes.Thessera;

builder.AddThessera(options =>
{
    options.AddHandlersFrom(typeof(RecordReading).Assembly);
    options.AddDomainEventsFrom(typeof(Reading).Assembly);

    options.UseEfCoreStateStore<ReadingWriteDbContext>(writeConnectionString);
});
```

That one call registers the `DbContext` with Wolverine's EF Core integration, the repository, the
aggregate tracker, the unit of work, the Postgres fault translators, the outbox durability, the
read-model rebuild runner and a dead-letter health check. There is an optional third parameter,
`Action<DbContextOptionsBuilder>`, if you need to configure the context further, and a trailing
`params Type[] forAggregates`: leave it empty to make this the host's **main store**, owning every
aggregate no other selected store claims — the common, single-store case above. Name one or more
aggregate types to make this an **ancillary** store next to another one already selected on the same
host (typically `UseMartenEventStore`), so a state-stored aggregate and an event-sourced aggregate
run side by side, each committing through its own store's unit of work. An aggregate claimed by two
stores, or a second store selected without `forAggregates`, fails at startup with a descriptive
message.

Your handlers now resolve `IRepository<Reading, ReadingId>` and never call `SaveChanges`: the unit
of work commits once per command, and the domain events land in the outbox in that same
transaction.

An aggregate passed to `RemoveAsync` is deleted in that same commit: its state row goes, the version
it was loaded at serving as the concurrency token, and its child entities go with it through EF
Core's cascade delete — the default for a required relationship, so keep it that way in your
mapping. The event it raised to announce the removal is written to the outbox like any other — see
[ADR 0027](../../docs/architecture/0027-an-aggregate-is-removed-through-its-repository.md).

### 3. Create the schema

The package does not run migrations for you. Use EF Core migrations for your own tables — the
processed-command table included, once it is mapped — and let Wolverine build its message storage —
say `ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)` in the migration job only, and
leave services on the default `Never`. The job runs the service's composition with
`RunAsMaintenanceJob()`, so it processes no message while it provisions
([ADR 0049](../../docs/architecture/0049-a-migration-job-runs-the-services-composition-as-a-maintenance-job.md)).

### 4. Rebuild a read model when a projection changes

```csharp
using GaWeCodes.Thessera.Persistence.EfCore.ReadModels;

await serviceProvider
    .GetRequiredService<StateStoredReadModelRebuildRunner<ReadingWriteDbContext>>()
    .RebuildAsync<Reading, ReadingId, ReadingState>(cancellationToken);
```

The runner is registered for you. It reads the stored state in batches, rehydrates each aggregate,
and hands it to your `IReadModelRebuilder<Reading, ReadingId>` — which you register. A state store
has no history to replay, so a rebuild reconstructs the read model from the current state.

**Clearing and refilling is a maintenance operation, not an online one.** The runner clears the read
model first and then writes it in batches, so until it finishes, queries see an empty and then a
partial model. A run that fails or is cancelled leaves it that way; nothing rolls back, and running
the rebuild again is the way back, since it starts by clearing. Nothing pauses the commands and
projections of that aggregate meanwhile, so a change made during the run can be missing from the
rebuilt model. Stop the services that handle them and run the rebuild as a one-off job; projections
still queued at that point run after the restart, on the rebuilt model, so write the aggregate's
version along with it and let their `Version` watermark skip what the rebuild already holds. Or
rebuild without downtime instead.

### 5. Rebuild a read model without downtime

```csharp
await serviceProvider
    .GetRequiredService<StateStoredReadModelRebuildRunner<ReadingWriteDbContext>>()
    .RebuildWithoutDowntimeAsync<Reading, ReadingId, ReadingState>(cancellationToken);
```

Implement `IStagedReadModelRebuilder<Reading, ReadingId>` instead of `IReadModelRebuilder`:
`BeginAsync` creates an empty shadow beside the live read model, `RebuildAsync` writes one aggregate
into it, `SwapAsync` makes it live, and `AbortAsync` discards it. For a read model EF Core maps to a
table of its own, `PostgresShadowTable<TContext, TReadModel>` does all four:

```csharp
using GaWeCodes.Thessera.Application.ReadModels;
using GaWeCodes.Thessera.Persistence.EfCore.Postgres.ReadModels;

public sealed class ReadingListRebuilder(ReadingReadDbContext context)
    : IStagedReadModelRebuilder<Reading, ReadingId>
{
    private readonly PostgresShadowTable<ReadingReadDbContext, ReadingListItem> _table = new(context);

    public Task BeginAsync(CancellationToken cancellationToken) => _table.BeginAsync(cancellationToken);

    public Task RebuildAsync(Reading reading, CancellationToken cancellationToken) =>
        _table.WriteAsync([ReadingListItem.From(reading)], cancellationToken);

    public Task SwapAsync(CancellationToken cancellationToken) => _table.SwapAsync(cancellationToken);

    public Task AbortAsync(CancellationToken cancellationToken) => _table.AbortAsync(cancellationToken);
}
```

The helper creates the shadow `LIKE` the live table, fills it with a binary `COPY` through the
context's mapping and value converters, and swaps it in one transaction that renames the shadow and
its indexes to the live names, so the schema your migrations know is unchanged. Readers wait for the
rename only. The swapped-in table keeps the live table's owner, privileges, comment, storage
parameters, replica identity and unlogged persistence, and a column the database generates is left
to the database for a row that holds the property's sentinel, as `SaveChanges` would. A table whose
columns, check constraints or indexes changed while the rebuild ran is not swapped in; run the
rebuild again. It refuses a table that a foreign key or a view involves, a `serial` default, owned or
complex types, table splitting and shadow properties, and a table that is partitioned or inherited,
has row-level security, triggers, rules or column privileges, or belongs to a publication; such a
read model implements the contract itself
([ADR 0047](../../docs/architecture/0047-a-swapped-shadow-table-keeps-what-the-live-table-carried.md)).

While the rebuild runs, the live read model keeps serving reads, and the projections of that
aggregate are parked rather than run, on every instance of the host. Once the shadow is swapped in
they are applied to it in order, so the live model is stale meanwhile, never partial. A run that
fails discards the shadow and applies the parked projections to the untouched live model; a run that
crashes is cleaned up the same way by any instance, about two minutes later. Two things are required:
the read model stores the aggregate's `Version`, and its projection handlers ignore an event that is
not newer — that is how a parked projection the rebuild already holds is dropped. An aggregate's read
models are rebuilt either all this way or all by clearing; the runner refuses a mix. A parked
projection that fails for a reason other than a transient fault is dead-lettered like a live one,
and the rest are still applied ([ADR 0048](../../docs/architecture/0048-a-held-back-projection-that-cannot-be-applied-is-dead-lettered.md)).
The marker and
the parked projections live in the schema `thessera_rebuilds` of the main message store's database,
which `ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)` creates
([ADR 0046](../../docs/architecture/0046-a-read-model-is-rebuilt-into-a-shadow-while-its-projections-are-parked.md)).

## Mixing this store with the event store

A host is no longer one store — it is one store *per aggregate*. Claim each aggregate on the store
that fits it:

```csharp
builder.AddThessera(options =>
{
    options.AddHandlersFrom(typeof(RecordReading).Assembly);
    options.AddDomainEventsFrom(typeof(Reading).Assembly);

    options.UseEfCoreStateStore<BillingWriteDbContext>(writeConnectionString, forAggregates: typeof(Invoice));
    options.UseMartenEventStore(writeConnectionString, typeof(Reading));
});
```

One of the two calls may omit `forAggregates` and become the host's main store, owning every
aggregate the other does not claim by name. A command handler still resolves
`IRepository<TAggregate, TKey>` for exactly one aggregate and commits through that aggregate's own
store; nothing here lets a single command span two stores. THSS0007 (in
`GaWeCodes.Thessera.Analyzers`) flags a command handler whose constructor injects `IRepository<,>`
for more than one aggregate, so a handler that would need to span stores is caught at compile time,
not at startup.

This is Thessera's own main/ancillary split — which aggregate belongs to which store. It is a
separate fact from Wolverine's own rule that a host runs exactly one message store tagged
**Main**; every other one must be **Ancillary** and enrolled against its own write context. Marten's
plain integration is always Main, so whenever this store shares a host with one, `PersistMessages`
self-selects Ancillary and gives its outbox tables their own schema
(`wolverine_<writecontext>`) — you see this only if you implement `IEfCoreDatabaseDriver` yourself;
the shipped PostgreSQL driver already does it for you.

## What it checks at startup

- The chosen **aggregate style matches the store**. An aggregate derived from
  `EventSourcedAggregateRoot` on a state store is refused by default: the state and the version are
  written correctly and the outbox is fed, but no stream is kept, and that loss is silent and
  permanent. If you mean it — a spike, or a migration you have planned — say
  `WithoutEventHistory()`.
- Every aggregate state is **mapped and self-bound** in the model.
- The write `DbContext` **maps the processed-command table**, when the host registers a
  domain-event policy.
- The write `DbContext` is registered with a **scoped** lifetime.
- The **rebuild tables** in `thessera_rebuilds` exist, when a read model implements
  `IStagedReadModelRebuilder` — created under `InfrastructureProvisioning.AtStartup`, verified
  otherwise.

## Failures you get back as `Result`, not exceptions

A unique-constraint violation becomes `Failure.Conflict` with the code from
`PersistenceFailureCodes`, naming the constraint. A concurrency conflict becomes a conflict failure
too. Transient Npgsql faults are retried with a cooldown before anything reaches the error queue.

## Limits

- **`net10.0` only.** No multi-targeting.
- **PostgreSQL only.** For another database, implement `IEfCoreDatabaseDriver` in
  `GaWeCodes.Thessera.Persistence.EfCore`.
- **Not trim-safe and not AOT-safe.** The adapter reflects over aggregate state, typed keys and
  child collections to build the model and to rehydrate an aggregate; EF Core itself is not fully
  trim-compatible either. Publish without `PublishTrimmed` and without `PublishAot`.
- EF Core is pinned below its next major version on purpose: the state reconciliation reads EF Core
  **metadata** APIs, which are not a stable application-level contract, so a major upgrade is not
  taken sight-unseen.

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
