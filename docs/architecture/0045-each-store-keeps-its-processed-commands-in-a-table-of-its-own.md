# 0045 — Each store keeps its processed commands in a table of its own

- **Status:** Accepted
- **Date:** 2026-12-09

## Context

[0044](0044-a-retried-policy-skips-the-commands-that-already-committed.md) gave every store a
processed-command log, and both stores named its table `thessera_processed_commands`. Marten
declares the table as one of its extended schema objects in the store's schema. EF Core maps it into
the consumer's write context, and the consumer's migration creates it. Each of the two reasons
about the table as if it alone owned it.

A host that selects both stores ([0016](0016-one-store-per-aggregate-not-per-host.md)) on one
database, with a policy registered, therefore has two schema owners for one table:

- When the EF Core migration runs first, Marten's provisioning finds a table that differs from its
  own declaration only by the primary key's name, and renames EF Core's constraint
  `PK_thessera_processed_commands` to its own. The next EF Core migration that touches the key no
  longer finds it.
- When Marten provisions first, the EF Core migration's `CREATE TABLE` fails because the table
  already exists.

Neither order is wrong, and a migration job may run them in either. The two logs never needed one
table to begin with: `PolicyRunner` looks a mark up, and stages it, only in the log of the store the
command is routed to, so a mark written by one store is never read by the other. The shared name
was an accident of naming, not a shared model.

The idempotent consumer keeps its processed-message table in the service's own database and writes
it in the same transaction as the handler's changes (Richardson, *Microservices Patterns*, 2018;
"Pattern: Idempotent Consumer", microservices.io). Each store's log satisfies that within its own
transaction; nothing in the pattern asks two transactions to share one table. Fowler describes the
cost of a database that more than one application integrates through: its schema can only change
with every one of them in step ("IntegrationDatabase", bliki, 2004). Two schema tools that each
believe they own a table are a small instance of that. Evans names the choice in the large: a
*Shared Kernel* is shared deliberately and changed only in agreement between its owners, and where
integration buys little, *Separate Ways* lets each side keep its own model (*Domain-Driven Design*,
2003, chapter 14). The two logs share nothing worth that agreement.

## Decision

Each store keeps its processed-command marks in a table of its own.

- **Marten's table is `thessera_marten_processed_commands`**, in the store's schema, with the index
  `ix_thessera_marten_processed_commands_processed_at`. Its columns and its primary key on
  `command_id` are unchanged, and it is still declared only when the host registers a policy.
- **EF Core's table stays `thessera_processed_commands`.** It lives in the consumer's migrations,
  so renaming it would make every consumer write a migration for nothing.
- **The name carries the store, not Marten's own prefix.** Marten reserves `mt_` for the tables it
  creates and manages; a table Thessera declares through Marten keeps Thessera's prefix.
- **The name is the same in every host,** not only in one that selects both stores. A name that
  depended on the host's stores would move Marten's marks to another table the day a host adds an
  EF Core store, losing them at the one moment a deploy makes retries likely.

A host with both stores, a policy and one write database now gets a schema that EF Core's
migrations and Marten's provisioning both accept, in either order.

This follows the precedent of [0017](0017-wolverine-main-ancillary-message-store.md), which gave an
ancillary EF Core message store a schema of its own so that two stores on one connection do not
claim the same tables. It departs from 0017 in one respect: 0017 left a single-store host
untouched, and this record renames Marten's table in every host, for the reason above.

## Consequences

- A host that selects both stores on one database starts, and its migrations run, regardless of
  whether EF Core or Marten creates its schema first. A test in
  `GaWeCodes.Thessera.Wolverine.Tests` covers both orders and a policy whose commands are routed to
  both stores.
- Every Marten host with a policy provisions a new table on its first start after the upgrade. The
  marks in the old `thessera_processed_commands` table are no longer read; a policy message retried
  across that deploy may run a Marten-routed command that already committed a second time — the
  same bound 0044 accepts for renaming a policy or command type. The old table is left in place; a
  Marten-only host may drop it.
- A host that already ran both stores on one database with this release's predecessor has a
  `thessera_processed_commands` table whose primary key Marten may have renamed. Renaming it back to
  `PK_thessera_processed_commands` restores what EF Core's migrations expect; the changelog gives
  the statement.
- `MartenProcessedCommandLog` is internal, so the public surface does not change. Under
  [0025](0025-a-stable-release-promotes-the-public-surface.md) the change still ships in the 2.0
  release, which is a release candidate, and the changelog marks it as breaking for a deployed
  database.
- 0044 remains in force; only the name of Marten's table changes.

## Alternatives considered

**EF Core owns the table, and Marten writes into it when both stores share a database.** Rejected:
whether two stores share a database is decided by connection strings, which can name the same
database in different ways, and Marten's provisioning would have to stand aside for a table whose
shape it no longer checks.

**Marten owns the table, and EF Core maps it with `ExcludeFromMigrations()`.** Rejected: it is a
switch the consumer has to set correctly in exactly one setup and must not set in any other, and a
host that sets it wrongly loses its table without a word.

**Giving Marten's primary key EF Core's name.** Rejected: it removes the renamed constraint but not
the failing `CREATE TABLE` when Marten provisions first.

**Renaming EF Core's table instead.** Rejected: EF Core's table is in the consumers' migrations,
Marten's is provisioned by the store itself, so moving Marten's costs the consumers nothing to write.

**Renaming Marten's table only in a host that selects both stores.** Rejected for the reason in the
decision: a host's marks would move with its topology.
