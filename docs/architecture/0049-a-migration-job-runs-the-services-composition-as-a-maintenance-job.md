# 0049 — A migration job runs the service's composition as a maintenance job

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

A service says `ProvisionInfrastructure(InfrastructureProvisioning.Never)` and leaves schema and
broker topology to a migration job, so that starting a second instance cannot change the database.
The job has to know everything the service needs — its stores, its processed-command table, its
rebuild schema, its exchange, its subscription queues and their bindings — and the only reliable
source of that is the service's own composition. Until now the only way to run that composition was
to start the service: the job then handled commands, consumed the subscription queues, delivered
outbox messages, ran the durability agents, recovered rebuilds, purged processed commands and
re-applied erasures, all while the real services were still running the previous version.

Provisioning and processing were one switch. A host either did not provision and processed, or
provisioned and processed. A job that should only provision — and, where a read model changed, run
a staged rebuild — could not be expressed.

## Decision

Whether a host processes messages is a second axis, independent of provisioning:
`ThesseraOptions.RunAsMaintenanceJob()`. A maintenance job starts with the service's composition and
provisions what `ProvisionInfrastructure` allows, but processes no message and runs none of the
service's background work.

- The choice lives in the wiring and is published as `IWiringSnapshot.RunsAsMaintenanceJob`. It may
  follow the registration of an adapter in the same callback, so an adapter reads it from the
  registered snapshot when its services are resolved, not when it registers.
- Core leaves out `ReadModelRebuildRecovery` and the handler startup check. A rebuild started from
  the job runs and its lease is renewed as usual; a crashed one is recovered by the services, which
  run the recovery anyway. A job handles no request, so a missing handler is the services' concern.
- The Wolverine runtime sets `Durability.NodeRole` to `NodeRole.Warmup`. Wolverine then still
  initialises and migrates its message storage and starts the transports — so the broker adapter
  declares and binds what it provisions — but starts no listener on an application endpoint, runs
  no durability agent, never takes leadership and recovers no inbox or outbox. The role is applied
  after the host's own Wolverine configuration, so a host cannot undo it by accident. The
  processed-command purger does not run.
- The Gdpr package reads keys in a job but never creates one, and does not re-apply erasure
  tombstones — the services do that at their start. Reading a key needs the master key, so a job
  that writes personal data, for example through a rebuild, needs only the reader's rights on it.

The second axis follows the twelve-factor app, "Admin processes" (XII): one-off administrative
processes — database migrations are its example — run against a release with the same code and
configuration as the app's regular processes. The maintenance role is what lets the job be that
same code without also being one of the regular processes. Humble and Farley, *Continuous
Delivery*, treat migrating the database as an automated, scripted part of deploying a release; the
job is that step. Leaving a crashed rebuild to the services rests on
Gray and Cheriton, "Leases" (SOSP 1989): a lease bounds how long a holder that has gone away blocks
others, and every service instance already watches for an expired one — and on Kleppmann,
*Designing Data-Intensive Applications*, chapter 8, which warns that a process paused or gone
cannot assume it still holds a lease; a short-lived job is the least suited holder of a recovery.
Reading the choice lazily follows the *Framework Design Guidelines* advice that properties may be
set in any order; we are not certain of the section, so we cite it without one.

It deliberately departs from Wolverine's own `DurabilityAgentEnabled = false`. That switch also
skips Wolverine's storage migration at startup, so a job would provision Marten and the broker but
not the message store. `NodeRole.Warmup` was made for a node that prepares the system without
serving it, and keeps the migration.

## Consequences

- A migration job is the service's composition plus two calls:
  `ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)` and `RunAsMaintenanceJob()`. It
  starts, optionally rebuilds a read model with `RebuildWithoutDowntimeAsync`, and stops.
- A message published while the job runs stays in its queue for the services; the job neither
  consumes it nor delivers outbox messages a service left behind.
- `IWiringSnapshot` gains a member. A type outside Thessera that implements it no longer compiles;
  the change ships with the next major version.
- The role relies on Wolverine's default `DurabilityMode.Balanced`. A host that switches to `Solo`
  still polls Wolverine's scheduled messages under the warm-up role; that is Wolverine's behaviour,
  not one Thessera can change.
- A rebuild that a job starts and that crashes is recovered only once a service instance runs. If
  none runs, its projections stay parked until one starts.
- A job that writes personal data for a subject without a key fails, as a receiving service does;
  only an owning service creates keys.
- Unchanged: the startup checks that verify infrastructure, the broker adapter, the stores, the
  rebuild gate and the master-key check. An EF Core store's processed-command table still comes from
  the consumer's migrations, which the job runs as before.

## Alternatives considered

- **A separate provisioning API that builds no host.** Rejected: it would have to mirror the
  composition of every adapter, and drift from it is exactly what a migration job must not have.
- **`DurabilityAgentEnabled = false` or `DurabilityMode.MediatorOnly`.** Rejected: the first skips
  the message-store migration, the second starts no transport and so declares no topology.
- **Make `ProvisionInfrastructure(AtStartup)` imply the maintenance role.** Rejected: a development
  host that provisions and processes is common and legitimate; the two are separate decisions.
- **Recover crashed rebuilds in the job as well.** Rejected for the reasons above: a short-lived
  process is a poor holder of a recovery the services already run.
