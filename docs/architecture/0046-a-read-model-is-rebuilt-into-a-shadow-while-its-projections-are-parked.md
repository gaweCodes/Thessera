# 0046 — A read model is rebuilt into a shadow while its projections are parked

- **Status:** Superseded by [0048](0048-a-held-back-projection-that-cannot-be-applied-is-dead-lettered.md)
  for a parked projection that cannot be applied; unchanged otherwise.
- **Date:** 2026-12-10

## Context

`IReadModelRebuilder<TAggregate, TKey>` rebuilds a read model by clearing it and refilling it from
the store. That is a maintenance operation: while it runs the read model is empty or partial, a
failed run leaves it that way, and a projection handled during the run can be lost, because its
write may land before the clear or be overwritten by the refill. The READMEs therefore told
consumers to stop every service that handles the aggregate's commands and projections first.

A read model has to be rebuilt whenever a projection changes, so stopping the services turns every
such change into downtime. What makes the rebuild online is the same on both stores:

- The read models belong to the consumer. They are written by its `IProjectionHandler`s into any
  store it likes and fed by Thessera's own projection queue, not by a Marten projection. Marten's
  Blue/Green projection versioning moves only the projections Marten owns and runs in its async
  daemon, so it does not reach them; moving them into Marten's daemon would bind them to the event
  store and break the state store ([0001](0001-one-domain-model-two-stores.md)).
- The consumer's projection handlers apply one event at a time to one target. They cannot write to
  the live model and a second one at once, and the `Version` watermark they keep detects a
  duplicate, not a gap.
- A host may run several instances, and a rebuild runs in one of them while the others keep
  handling commands and projections.

## Decision

An aggregate's read models can be rebuilt into a shadow beside the live ones and swapped in once
complete, while the projections of that aggregate are parked and applied afterwards. The live read
models keep serving reads meanwhile; they go stale for the duration, which a rare operation can
afford.

- **The contract.** `IStagedReadModelRebuilder<TAggregate, TKey>` in Application has `BeginAsync`
  (create an empty shadow, replacing one left behind), `RebuildAsync` (write one aggregate into
  it), `SwapAsync` (make it live, atomically for readers) and `AbortAsync` (discard it, also when
  there is none). Its read model stores the aggregate's `Version`, and its projection handlers
  ignore an event that is not newer; that is a requirement here, where elsewhere it is advice. An
  aggregate's read models are rebuilt either all this way or all by clearing, and the runner
  refuses a mix: a read model cleared in place would serve partial data while its siblings' stay
  whole.
- **The runners.** `StateStoredReadModelRebuildRunner<TContext>.RebuildWithoutDowntimeAsync` and
  `EventSourcedReadModelRebuildRunner.RebuildWithoutDowntimeAsync` read the aggregates as their
  `RebuildAsync` does and hand them to `ReadModelRebuildWriter.RebuildWithoutDowntimeAsync`, which
  owns the flow common to both stores.
- **The gate.** `IReadModelRebuildGate` in Core is a durable marker per aggregate name with an owner
  and a lease, plus the table projections are parked in. `PostgresReadModelRebuildGate` in
  `GaWeCodes.Thessera.Npgsql` implements it in the schema `thessera_rebuilds` of the main message
  store's database ([0017](0017-wolverine-main-ancillary-message-store.md)): Marten registers it
  when it is selected, otherwise the EF Core store on PostgreSQL does. A startup check creates the
  tables under `ProvisionInfrastructure(AtStartup)` and otherwise verifies them; it runs only when a
  staged rebuilder is registered.
- **Parking.** Before it runs a projection, the projection handler asks `ProjectionParking` whether
  the event's aggregate has a marker; only aggregates with a staged rebuilder are asked about, so
  the others pay nothing. A marked event's envelope is parked, once per event, and the projection
  does not run.
- **The flow.** Commit the marker; build every shadow in batches of
  `ReadModelRebuildWriter.BatchSize`, renewing the lease; swap every shadow; mark the marker as
  draining; apply the parked projections in the order they were parked and delete each after it ran;
  remove the marker once nothing is parked. Projections stay parked while draining, so the order per
  aggregate holds. A run that fails before the swap aborts every shadow and drains onto the live
  models instead, then rethrows.
- **The lease.** The marker is held for 2 minutes and renewed every 30 seconds. A run that loses it
  stops without swapping. `ReadModelRebuildRecovery` checks every minute for a marker whose lease
  ran out, claims it on one instance only, aborts the shadows if the run had not reached draining,
  and drains. A swap that succeeded just before a crash leaves nothing to abort, and the drain then
  runs onto the new model; either way the result is correct.
- **An EF Core helper.** `PostgresShadowTable<TContext, TReadModel>` in
  `GaWeCodes.Thessera.Persistence.EfCore.Postgres` implements the shadow for a read model mapped as
  an entity of its own table: `CREATE TABLE … (LIKE … INCLUDING ALL)`, a binary `COPY` driven by
  the EF Core model including value converters, and a swap that drops the live table, renames the
  shadow and its indexes to the live names, and continues identity columns — in one transaction
  under an `ACCESS EXCLUSIVE` lock on both tables.

Why no change is lost, given one read model per aggregate type — the premise
`IReadModelRebuilder` already makes:

- The marker commits before the runner reads any state or stream, so every change committed before
  it is in the scan.
- A projection handled after the marker committed is parked and later applied to the swapped-in
  model; the `Version` watermark drops it when the scan already holds it.
- A projection that missed the marker but writes only after the swap meets the new model, which
  holds an equal or higher `Version`, and is dropped.
- Removing the marker and parking exclude each other through row locks, so no projection is parked
  behind a marker that is already gone.

The design follows Greg Young's copy-and-replace for a live system (*Versioning in an Event Sourced
System*, "Copy and Replace", section "With a System Live"), Martin Fowler's blue-green switch
(bliki "BlueGreenDeployment") and Oskar Dudycz's blue-green projection rebuild, which uses the
entity version in the event metadata for idempotency ("Guide to Projections and Read Models in
Event-Driven Architecture", 2023). It departs from them in one respect: they keep the old model
current and let the new one catch up, while here the changes are held back and applied only after
the swap, because the consumer's handlers cannot write to two targets.

## Consequences

- Rebuilding a read model no longer needs downtime, on either store, and a failed rebuild leaves the
  live read model whole instead of empty.
- The live read model is stale for the duration of the rebuild: changes to that aggregate become
  visible only after the swap. A query that must see its own write cannot rely on it meanwhile.
- Each projection of an aggregate with a staged rebuilder costs one round trip to the gate, whether a
  rebuild runs or not.
- A parked projection that fails during the drain stops the drain; the marker stays, the aggregate's
  projections stay parked, and the recovery retries after the lease runs out. A poison projection
  therefore holds that aggregate's read models stale until it is fixed.
- Only one rebuild per aggregate runs at a time; starting a second one fails while a marker exists.
- A shadow cannot be mixed with clear-and-refill for the same aggregate, and the read model has to
  store the `Version`.
- The EF Core helper refuses what a rename cannot swap safely: a table referenced by a foreign key
  or a view, a `serial` default, owned or complex types, table splitting and shadow properties. Such
  a read model implements the contract itself.
- A store other than PostgreSQL needs its own `IReadModelRebuildGate`; without one, a host with a
  staged rebuilder does not start.

## Alternatives considered

- **Marten's projection versioning.** Reaches only projections Marten owns, so neither the
  consumer's read models nor the state store; see Context.
- **Writing to the live and the shadow model at once.** The consumer's handlers would have to write
  to two targets, and an event handled while the shadow is half built would have to be applied to a
  row the scan may not have written yet.
- **Stopping the projection queue.** Pauses every aggregate's projections on every instance, not
  just the rebuilt one, and has to be coordinated across every instance of the host.
- **Swapping by copying** (`TRUNCATE` and `INSERT … SELECT` inside one transaction). Needs no
  renaming of indexes, but blocks readers for the whole copy instead of for a rename.
- **A second `DbContext` with a redirected table name** for the helper's writes. Needs a model cache
  key per table name and still has to map every index and constraint by name; the `COPY` reads the
  same metadata and is faster.
- **Duplicating the gate in Marten and EF Core.** Both stores already reference
  `GaWeCodes.Thessera.Npgsql`, so one implementation serves both.
