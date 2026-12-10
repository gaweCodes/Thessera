# 0047 — A swapped shadow table keeps what the live table carried

- **Status:** Accepted
- **Date:** 2026-12-10

## Context

[0046](0046-a-read-model-is-rebuilt-into-a-shadow-while-its-projections-are-parked.md) rebuilds a
read model into a shadow and swaps it in. Its EF Core helper, `PostgresShadowTable<TContext,
TReadModel>`, creates the shadow `CREATE TABLE … (LIKE … INCLUDING ALL)`, fills it by binary `COPY`
and swaps it by dropping the live table and renaming the shadow. Reviewing it showed that the swap
replaced more than the rows:

- `LIKE … INCLUDING ALL` copies columns, defaults, constraints, indexes, identity, storage and the
  comments on columns, constraints and indexes, but not the table's owner, privileges, comment,
  storage parameters, replica identity, persistence, triggers, rules, row-level security, column
  privileges or publication membership (PostgreSQL documentation, `CREATE TABLE`, the `LIKE`
  clause). A table someone had granted `SELECT` on lost that grant at the first rebuild.
- The `COPY` wrote every mapped column, including one the database generates. A row whose key or
  defaulted column still held the CLR default stored that default, where `SaveChanges` would have
  let the database fill the column (EF Core documentation, "Generated Values").
- The shadow is a copy of the live table as it stood at `BeginAsync`. A migration applied while the
  rebuild ran was silently undone by the swap.
- The lease of 0046 was renewed in the background, but a renewal that failed was swallowed without a
  trace, a lease that could no longer be renewed was never given up, and the drain after the swap
  ran under the caller's token rather than the lease's, so a run whose marker had been taken over
  kept draining beside the instance that claimed it.

This record extends 0046 and does not supersede it, as [0022](0022-retired-domain-events-are-upcast-when-read.md)
extends 0021.

## Decision

The swapped-in table carries what the live table carried, or the helper refuses before it builds.

- **Carried over at the swap.** Inside the swap's transaction, after the rename,
  `PostgresShadowTable` gives the new table the live table's owner, privileges (granted anew by the
  owner, with their grant option), table comment, storage parameters and replica identity. An
  unlogged live table gets an unlogged shadow.
- **Refused at `BeginAsync`.** A table that is partitioned or takes part in inheritance, has
  row-level security or policies, triggers, rules, column privileges, or is named by a publication
  is refused with the reason in the message. Each of them either cannot be recreated from the
  catalog without the consumer's intent or, for a publication, would change replication behind the
  consumer's back. Such a read model implements `IStagedReadModelRebuilder` itself.
- **Store-generated values.** A column the EF model marks as generated on add — a database default
  or an identity — is left out of the `COPY` for a row whose value equals the property's sentinel, so
  the database fills it as it would for `SaveChanges`. Rows are grouped by which columns they leave
  out, one `COPY` per group.
- **Drift is refused at the swap.** Under the swap's lock the helper compares the columns, check
  constraints and index definitions of shadow and live table and throws when they differ; the
  shadow is not swapped in, and the run discards it and drains onto the live table as for any other
  failure. Running the rebuild again builds a shadow of the migrated table.
- **The lease.** A failed renewal is logged as a warning. Once no renewal has succeeded for the
  lease's full duration the run logs an error and treats the lease as lost, as it already did when
  another owner had taken it over. The drain runs under the lease's token, so a lost lease stops it
  and surfaces as the lost-lease `InvalidOperationException`; discarding shadows after a failure
  stops when the lease is lost.

Martin Fowler's blue-green switch (bliki "BlueGreenDeployment"), on which 0046 rests, keeps the two
environments as identical as possible; carrying over the table's metadata is what keeps the renamed
shadow identical to the table it replaces. What is copied and what is not follows the PostgreSQL
documentation of `CREATE TABLE … LIKE`, and the handling of generated values follows the EF Core
documentation cited above. Refusing what cannot be carried follows 0046's existing stance for
foreign keys and views rather than any published source.

## Consequences

- A rebuild no longer drops grants, the owner, the comment, storage parameters or the replica
  identity, so a reporting role keeps reading the table after it.
- Grants are re-created by the owner, so a grant originally made by another role shows the owner as
  grantor afterwards.
- More tables are refused than before. A consumer with a trigger or row-level security on a read
  model has to implement the shadow itself.
- A migration that changes the read model's table during a rebuild makes the rebuild fail instead of
  being undone; the consumer runs it again.
- A rebuild with rows that leave generated columns to the database issues up to one `COPY` per
  distinct combination, slower than a single stream. A row holding a client-generated key that
  equals the sentinel still gets the database's value, as `SaveChanges` would give it.
- Not carried over and not refused: the tablespace, per-column statistics targets and extended
  statistics objects beyond those `LIKE` copies. A consumer relying on them sets them again.
- An instance whose database stays unreachable stops its rebuild once the lease has run out, and the
  log says why.

## Alternatives considered

- **Swap by `TRUNCATE` and `INSERT … SELECT`.** Keeps every property of the live table, but blocks
  readers for the whole copy instead of for a rename; already rejected in 0046.
- **Copy everything the catalog holds, triggers and policies included.** Recreating a trigger or a
  policy from `pg_get_triggerdef` or `pg_policy` is possible, but it re-creates objects the consumer
  manages through migrations under names and owners the helper chooses. Refusing keeps the
  consumer in charge.
- **Leave the metadata to the consumer.** Documented, it is easy to miss, and the first sign is a
  failed query in production after a rebuild.
- **Write the generated columns as stored.** Simpler, but the rebuilt row would differ from what
  `SaveChanges` writes for the same entity.
- **Rebuild the shadow when drift is found.** Would hide a migration racing the rebuild and double
  its duration; failing lets the operator decide.
