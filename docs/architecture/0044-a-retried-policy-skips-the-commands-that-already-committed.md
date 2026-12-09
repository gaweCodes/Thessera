# 0044 — A retried policy skips the commands that already committed

- **Status:** Superseded by [0045](0045-each-store-keeps-its-processed-commands-in-a-table-of-its-own.md)
  for the name of Marten's processed-command table; unchanged otherwise.
- **Date:** 2026-12-08

## Context

A domain-event policy sends each of its commands in a scope and a transaction of its own
([0028](0028-domain-event-policies-turn-an-event-into-commands.md)). When one of them fails, the
message is retried, and every command is sent again — the ones that already committed included.
0028 accepted that and asked for commands that are idempotent.

That demand is easy to state and easy to miss. A removal command that treats "already gone" as
success meets it; a command that appends, counts or opens something new does not, and the retry
then does its work a second time. Nothing fails, so nothing reports it.

The established answer is the *Idempotent Receiver* (Hohpe, Woolf, *Enterprise Integration
Patterns*, 2003): a receiver that remembers which messages it has processed and discards a
duplicate. Richardson gives its usual form for a service with its own database, as the *Idempotent
Consumer* — a table of processed message IDs, written in the same transaction as the handler's own
changes, so that the work and its mark commit or roll back together (*Microservices Patterns*,
2018; "Pattern: Idempotent Consumer", microservices.io). Helland argues the same from the other
side: under at-least-once delivery a receiver has to remember what it has seen, and for as long as
a duplicate can still arrive ("Life beyond Distributed Transactions", CIDR 2007; "Idempotence Is
Not a Medical Condition", *ACM Queue*, 2012).

## Decision

Every store remembers the policy commands it has processed, and a retried policy skips the ones it
finds.

- **The receiver is the command, not the message.** One policy message fans out into several
  commands, each committed on its own, so remembering the message would remember too little. Each
  command a policy decides gets an identity derived from what decided it: the event's ID, the
  policy's type, the command's type and its ordinal among commands of that type from that policy.
  The same event decided by the same policy yields the same identities on every attempt. This is
  where Thessera departs from Richardson, who marks the incoming message.
- **`Decide` is a pure function of the event and its metadata.** An identity derived from position
  is only as stable as the commands `Decide` returns: the same event must yield the same commands,
  in the same order, on every attempt. This is the contract of a decider — a function from what
  happened to what follows, with no state of its own (Chassaing, "Functional Event Sourcing
  Decider", 2021) — and the same reason Fowler gives for keeping external queries out of anything
  that is replayed ("Event Sourcing", 2005, "External Queries"). `IDomainEventPolicy` states the
  contract, and analyzer rule THSS0012 warns on a policy whose constructor takes a dependency, the
  usual way an answer that can change between two attempts gets in. It is a warning, not an error:
  a dependency that cannot change, such as configuration, is legitimate, and a compiler cannot tell
  the two apart.
- **The identity is a name-based UUID.** It is a version 8 UUID over a SHA-256 hash of those four
  parts in a fixed namespace (RFC 9562, §5.8, and the name-based example of Appendix B.2). Version 5
  would be the textbook choice, but it hashes with SHA-1, which the build refuses (`CA5350`), and
  the identity is compared, never inverted, so any stable hash serves.
- **Type names enter the identity without assembly versions.** A non-generic type contributes its
  full name. A generic type contributes its definition's full name and its arguments, formatted the
  same way, because `Type.FullName` of a constructed generic type embeds each argument's
  assembly-qualified name — and so its version, which would change every identity on every release.
  Renaming or moving a policy or command type changes its identities as well; unlike an event's
  type, which keeps its persisted `[EventName]`
  ([0021](0021-a-stored-domain-event-changes-only-by-addition.md)), it gets no persisted name of its
  own, because a mark lives only for the retention below, and a rename deployed within it costs at
  most one duplicate run of a command whose message is retried across the deploy.
- **The receiver is `PolicyRunner`.** It derives each identity, and in the command's own scope
  looks it up in the processed-command log of the store the command is routed to, before sending
  the command through `ISender`. If it is there, the command is skipped. If not, the mark is staged
  in that scope and commits with the handler's changes — the transaction that makes the work
  durable makes its mark durable, as Richardson prescribes. A handler that fails without committing
  takes its staged mark down with its scope. The runner is the one place that knows a command came
  from a policy, so the identity is passed nowhere; the pipeline and its unit-of-work behaviour stay
  unaware of deduplication.
- **A skip is reported.** It is logged at `Information` with the command's type and identity, and
  recorded as a `thessera.policy_command.skipped` event on the current activity, so a retry that
  ran nothing is visible rather than silent.
- **The seam is `IProcessedCommandLog`** in `GaWeCodes.Thessera.Core.Persistence`: look up, stage,
  refresh, purge. Each store implements it over its own transaction:
  - **Marten** keeps the marks in a `thessera_processed_commands` table in the store's schema,
    declared as one of Marten's extended schema objects, so it is created or migrated like the
    store's own tables.
  - **EF Core** maps the table into the consumer's write context with
    `modelBuilder.MapThesseraProcessedCommands()`, and the consumer's own migration creates it, the
    way an EF Core outbox or inbox is added to a consumer's model elsewhere. A host that registers a
    domain-event policy refuses to start while any EF Core write context lacks the mapping — every
    one, not only those a policy command reaches, because which store a policy's commands are routed
    to is decided by their handlers and is not known when the host starts.
- **A host that runs policies without a log refuses to start.** A startup check in Core requires,
  as soon as a policy is registered, a processed-command log next to every unit of work the
  container holds, keyed or unkeyed, apart from the no-op one of a host without a store. The stores
  shipped with Thessera register their log themselves; the check catches a store of a consumer's own
  that forgot to, which would otherwise run every retry in full and say nothing. A configuration
  error is reported where it is made, not where it does damage (Shore, "Fail Fast", *IEEE
  Software*, 2004).
- **Marks are kept as long as a duplicate can arrive.** A policy message is retried for less than a
  minute and then rests in dead-letter storage, from where it can be replayed until it expires
  ([0029](0029-dead-letters-expire.md)). A background service in the Wolverine package therefore
  deletes marks older than the dead-letter expiry plus a day, once the host has started and then
  every hour. With dead-letter expiry turned off, marks are kept for good, because a dead letter is.
- **Retention slides.** A skip refreshes its mark to the time of the skip, at once and outside the
  command's transaction, since a skipped command has none. A message that keeps arriving keeps its
  marks, whether or not a replayed dead letter starts a new expiry — remembering for as long as a
  duplicate can still arrive is Helland's condition, and the last arrival, not the first, is what
  bounds it. A refresh never moves a mark back in time.
- **It is always on.** A store that runs policies remembers their commands; there is no option to
  turn it off. The easy way stays the correct one (Abrams, "The Pit of Success", 2005).

## Consequences

- A policy retry runs only the commands that have not committed yet. 0028's demand that policy
  commands be idempotent no longer carries the retry; it still holds for every other path a command
  can arrive by twice, which this record does not cover.
- Only commands sent by `PolicyRunner` are looked up and marked. A command sent through `ISender`
  anywhere else is neither.
- A handler that commits and then returns a failure has committed its mark too, so a retry skips
  it. Its changes are durable, which is what the mark records.
- Two attempts that race for the same command both pass the lookup, and the second commit fails on
  the mark's primary key. The store's fault translator turns that into a conflict, the policy
  message is retried, and the next attempt finds the mark.
- The identity is persisted, so its derivation is a persisted format: changing it inside the
  retention window would let a retry run a command a second time. A deploy that reorders the
  commands a policy decides for one event has the same effect on a message retried across it,
  since `Decide` runs with the code deployed then.
- A policy that breaks the determinism contract does worse than run a command twice: if a retry
  decides different commands, a command that never ran can take a position whose mark exists, and
  is skipped as if it had. THSS0012 narrows that risk; it cannot rule it out, since `Decide` can
  still read a clock or a static.
- The event itself can change between two attempts. A `[PersonalData]` field whose subject was
  erased in between ([0031](0031-personal-data-in-events-is-crypto-shredded.md)) is read as its
  fallback on the retry, so a policy that decides how many commands to send from such a field
  breaks the contract through no dependency at all. Deciding from identifiers, never from personal
  data, avoids it.
- For EF Core this is a breaking change: a host with a policy needs the mapping and a migration
  before it starts. Under [0025](0025-a-stable-release-promotes-the-public-surface.md) it ships in
  the 2.0 release, which is still a release candidate. `IProcessedCommandLog`,
  `MapThesseraProcessedCommands` and `ProcessedCommandRetentionRegistration` are new public surface;
  so is THSS0012, a warning and therefore not breaking under 0025.
- A consumer's own store that runs policies has to register an `IProcessedCommandLog` beside its
  unit of work, or the host does not start.
- Every policy command costs one more lookup and one more row in its transaction; every skip costs
  one more update.

## Alternatives considered

**Documenting the demand for idempotent commands, and nothing else.** Rejected: it leaves the
consequence of a missed case silent, and the duplicate surfaces only as wrong data.

**One durable message per decided command**, a *Splitter* (Hohpe, Woolf, 2003) in front of the
command handlers, so that each command is retried on its own. Rejected: the commands would become
persisted messages, the format 0028 set out to avoid, and the duplicate problem would move to each
of them rather than go away.

**Recording progress in the policy runner** after each command committed. Rejected: the progress
record and the command's work are two transactions, and a crash between them leaves exactly the
duplicate this record is about. The runner stages the mark *before* the command and lets the
command's own commit carry it; that is the difference.

**Looking the identity up in the unit-of-work behaviour**, with the runner handing it over through
a scoped holder. Rejected: the holder is an *Ambient Context* (van Deursen, Seemann, *Dependency
Injection Principles, Practices, and Patterns*, 2019, chapter 5) — a value a component depends on
without declaring it — and it gave a behaviour whose job is committing a second job that only
policy commands need. The runner already owns the scope the command runs in, so it can stage the
mark there itself.

**Deriving the identity from the command's content** rather than its position. Rejected: two
commands of a policy may be equal by value and still both meant to run, and a command whose content
holds a time or a generated value would never match its earlier attempt.

**A persisted name for policy and command types**, like an event's. Rejected for now: it would put
an attribute on every policy and command for a format that lives only for the retention window, and
the cost of a rename is bounded by that window.

**THSS0012 as an error.** Rejected: it would refuse legitimate dependencies, and under 0025 a new
rule of severity `Error` is a breaking change.

**Thessera mapping and creating the EF Core table itself.** Rejected: it needs DDL per database
behind the driver seam, outside the consumer's migrations, for a table that lives in the
consumer's database and belongs in its migration history like any other.