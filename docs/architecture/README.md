# Architecture decisions

This directory holds the architecture decision records (ADRs) behind Thessera's design: the
decisions that a package README states as fact, together with what was weighed against them and
rejected. A README tells a consumer what holds. An ADR tells a maintainer why it was decided that
way, which is the part that is otherwise lost.

The vocabulary these records use is defined once in [`../glossary.md`](../glossary.md).

## How the pieces fit together

Every package README describes one package. This section is the only place that describes the shape
they form, because no single README can own it. It deliberately lists no API: for that, read the
package's own README, or the type.

### The stack

Four layers, and the rule that gives the family its shape is that dependencies only ever point
downwards.

- **`Domain`** sits at the bottom and depends on nothing but the BCL — not even on the other
  Thessera packages. That is what lets a domain project prove it has no framework in it.
- **`Application`** adds the contracts an application layer talks to and depends only on `Domain`.
  Still no runtime, no container, no broker.
- **`Core`** implements those contracts: the composition root, the dispatcher, domain-event
  delivery, projection dispatch, the startup checks. It depends on the two packages above plus the
  `Microsoft.Extensions.*.Abstractions`, and on no vendor at all — see
  [0002](0002-core-carries-no-runtime.md).
- **Everything else** sits on top of `Core` and is where the vendors appear. `Wolverine` brings the
  message engine; `Npgsql` brings PostgreSQL error translation; the two persistence packages bring
  a store; `Messaging.RabbitMq` brings a transport; `Gdpr` brings crypto-shredding of personal data
  in events; `Gdpr.OpenBao` sits on `Gdpr` alone and keeps its master key in OpenBao.

The graph above `Core` is not a tree — both store packages sit on `Wolverine` *and* on `Npgsql`,
because an outbox needs the engine and PostgreSQL errors are shared by both stores. `Testing` sits
beside all of it, on `Domain`, `Application` and `Core`, and belongs in test projects only.
`Analyzers` sits beside `Testing` rather than on top of anything: it is the one package with no
Thessera reference at all, resolving `Domain`'s types by metadata name instead — see
[0014](0014-a-compile-time-analyzer-catches-four-startup-checks.md).

Exactly two of our packages are a store package: `Persistence.EfCore.Postgres` or `Persistence.Marten`.
A host picks one of them as its main store; either may also be added a second time, for a named set
of aggregates, as an ancillary store — see [0016](0016-one-store-per-aggregate-not-per-host.md). The
rest follow from that choice, from whether the service talks to a broker, or from whether its events
carry personal data.

### How a command travels

```text
  ISender.SendAsync(command)
      │
      │   pipeline behaviours, lower order further out
      ├── LoggingBehavior             order 0
      ├── ExceptionToResultBehavior   order 100
      ├── UnitOfWorkBehavior          order 300
      │        │
      │        └── your handler ── IRepository ── aggregate raises domain events
      │
      └── commit — one transaction, both halves or neither:
              the state (or the appended event stream)
              + a DomainEventEnvelope per uncommitted event, into the outbox
                   │
                   ▼
          domain-event queue — durable, partitioned by <aggregate-name>/<id>
                   │
                   ├── integration-event mappers ──► sink ──► transport ──► broker
                   │
                   ├── ProjectionEnvelope ──► projection queue, same partitioning
                   │        │
                   │        └── IProjectionHandler<TDomainEvent>
                   │
                   └── PolicyEnvelope ──► policy queue, same partitioning
                            │
                            └── IDomainEventPolicy<TDomainEvent> ──► commands, back through ISender
```

What the picture is trying to make obvious:

- **The handler never commits.** It loads an aggregate through `IRepository`, calls a method on it,
  and returns. The aggregate collects the events it raised; the unit of work is what persists them,
  once per command, driven by the behaviour at order 300.
- **State and events are written together or not at all.** On a state store the aggregate's state is
  reconciled into the change tracker and saved with the outbox rows in one `SaveChanges`; on an
  event store the events are appended to the stream at the expected version and saved with the
  outbox rows in one `SaveChanges`. This single transaction is why one command may only reach
  aggregates claimed by the same store — a host may otherwise select more than one store at once,
  routing each aggregate to exactly one of them — see
  [0016](0016-one-store-per-aggregate-not-per-host.md).
- **A failed commit is an answer, not an exception.** The fault translators turn a unique-constraint
  violation or a concurrency conflict into a `Failure`, and the command returns a failed `Result` —
  see [0006](0006-persistence-failures-as-result.md).
- **Delivery happens after the commit, and asynchronously.** Everything below the transaction runs
  off durable queues, so it survives a crash and is retried. Delivery is therefore at-least-once and
  projections must be idempotent; the aggregate `Version` on the metadata is the intended watermark.
- **Projections run behind integration events, on their own queue.** A slow projection cannot hold
  up domain-event delivery, and a dead-lettered projection means a read model that stays wrong until
  it is rebuilt — which is why the dead-letter health check reports *degraded* rather than healthy.
  A read model with a staged rebuilder is rebuilt beside the live one, while its aggregate's
  projections are parked and applied after the swap — see
  [0046](0046-a-read-model-is-rebuilt-into-a-shadow-while-its-projections-are-parked.md). A parked
  projection that cannot be applied is dead-lettered like a live one instead of blocking the rest —
  see [0048](0048-a-held-back-projection-that-cannot-be-applied-is-dead-lettered.md).
- **A policy reacts to an event with commands, on a queue of its own.** It decides which commands
  follow from an event; each is sent through `ISender` in a scope and a unit of work of its own, so
  a reaction that reaches another aggregate never shares the original transaction. Only the event is
  persisted — the commands are decided when the message is handled — see
  [0028](0028-domain-event-policies-turn-an-event-into-commands.md). A command that fails only
  because its data subject was erased is not retried, since no retry can succeed — see
  [0039](0039-an-erased-data-subject-is-an-expected-failure.md). A retry skips the commands that
  already committed, which asks `Decide` to decide the same commands from the same event every time
  — see [0044](0044-a-retried-policy-skips-the-commands-that-already-committed.md).
- **Removing an aggregate is a change like any other.** `IRepository.RemoveAsync` marks it, the
  same commit deletes its row or its stream, and the event it raised to announce the removal is
  what policies and projections react to — see
  [0027](0027-an-aggregate-is-removed-through-its-repository.md).
- **Without a transport package nothing leaves the service.** The sink falls back to one that logs a
  warning per discarded integration event. In-process work is unaffected.
- **Every queue partitions by `<aggregate-name>/<id>`**, so the events of one aggregate are handled
  in order while different aggregates proceed in parallel. That key is the stream key, and it is a
  persisted wire format — see [0003](0003-stream-key-is-a-wire-format.md).

## The records

### The design

- [0001 — One domain model, two stores](0001-one-domain-model-two-stores.md). The core bet: the
  same aggregate runs state-stored or event-stored, and the store is a wiring decision. Why the two
  directions are not symmetric.
- [0002 — The composition root carries no runtime](0002-core-carries-no-runtime.md). Why
  `GaWeCodes.Thessera.Core` is buildable without a message engine, what the `IRuntimeActivator`
  seam carries, and the honest limit that an outbox has to know the engine.
- [0003 — The stream key is a wire format](0003-stream-key-is-a-wire-format.md). Why the rendering
  of an identity is pinned per value type, and why `decimal`, `enum` and `DateTime` keys are
  refused outright.
- [0004 — One store per host](0004-one-store-per-host.md). Why a second store is an error rather
  than a supported topology, and why `WithoutEventHistory()` is spelled as a method call.
- [0005 — Reflection-based discovery](0005-reflection-discovery-no-trimming.md), and therefore no
  trimming and no AOT. Including the consequence no analyzer reports: on a trimmed build the
  handler startup check compares nothing with nothing and reports success.
- [0006 — Persistence failures as `Result`](0006-persistence-failures-as-result.md), not as
  exceptions. How a driver exception becomes a `Failure`, and what deliberately stays an exception.
- [0014 — A compile-time analyzer catches four of the startup checks](0014-a-compile-time-analyzer-catches-four-startup-checks.md).
  Which four conventions moved from a running host, or a test nobody was required to write, into
  `dotnet build` itself — and why the store/aggregate match stayed out.
- [0015 — Two more analyzer rules catch the aggregate- and entity-state self-binding mistake](0015-two-more-analyzer-rules-catch-self-binding.md).
  Why 0014's claim that the compiler already prevents a mismatched `TSelf` was wrong, and the two
  rules that catch what it does not.
- [0016 — One store per aggregate, not one store per host](0016-one-store-per-aggregate-not-per-host.md).
  Why 0004's single-transaction guarantee only ever needed one store per *command*, how a host now
  claims aggregates for an ancillary store, and the `THSS0007` compile-time twin of the routing check.
- [0017 — Wolverine's own Main/Ancillary message store, mapped from ours](0017-wolverine-main-ancillary-message-store.md).
  The second, independent main/ancillary split 0016 did not cover: Wolverine allows exactly one
  message store tagged Main per host, Marten cannot be anything else, and every EF Core store now
  self-selects Main or Ancillary at `Activate()` time.
- [0018 — An analyzer rule catches a handler bypassing the unit of work](0018-analyzer-catches-unit-of-work-bypass.md).
  Why a command handler injecting a raw `DbContext` or Marten `IDocumentSession` is a silent hole in
  the one-transaction guarantee, and the `THSS0008` compile-time rule that now catches it.
- [0019 — An EF Core aggregate state's `Version` must be the concurrency token](0019-version-must-be-the-concurrency-token.md).
  Why optimistic concurrency on the state store is enforced by a startup check rather than left to
  the consumer's mapping, and why the adapter does not configure the token itself.
- [0020 — An aggregate's parameterless constructor must be private](0020-aggregate-parameterless-constructor-must-be-private.md).
  Why `THSS0003` and the convention test now enforce the private constructor the Domain README always
  asked for, instead of only rejecting a public one.
- [0021 — A stored domain event changes only by addition; anything else is a new event](0021-a-stored-domain-event-changes-only-by-addition.md).
  What an old payload meets when the type it is read into has changed, and why everything but an
  added property gets a new event name while the retired type stays readable.
- [0022 — Retired domain events are upcast when read, in one place for both stores](0022-retired-domain-events-are-upcast-when-read.md).
  How a retired event declares its successor with `IRetiredDomainEvent<TSuccessor>`, so that the
  domain sees only the current version, on the envelope path and the stream path alike.
- [0027 — An aggregate is removed through its repository](0027-an-aggregate-is-removed-through-its-repository.md).
  Why erasure is `IRepository.RemoveAsync` inside the unit of work, how each store carries it out,
  and why the aggregate announces its own removal and removing it twice is success.
- [0028 — A domain-event policy turns an event into commands, on its own queue](0028-domain-event-policies-turn-an-event-into-commands.md).
  How one aggregate's event reaches dependent aggregates within a context, why only the event is
  persisted, and why every command runs in a scope of its own.
- [0029 — Dead letters expire, by default after 30 days](0029-dead-letters-expire.md).
  How personal data resting in dead-letter storage is bounded by time, and why Thessera does not try
  to find it by aggregate.
- [0030 — Integration events dead-letter into the message store, not the broker](0030-integration-events-dead-letter-into-the-message-store.md).
  Why a subscriber queue dead-letters into Wolverine's storage, where expiry and the health check
  reach it, and why a queue declared by an earlier version has to be recreated once.
- [0031 — Personal data that must live in events is crypto-shredded](0031-personal-data-in-events-is-crypto-shredded.md).
  How a dedicated package encrypts marked fields per data subject and turns erasure into a key
  deletion, for the aggregates whose event-sourced state is itself personal, and why erasures are
  re-applied at every start.
- [0032 — An identity that must stay findable is keyed by a versioned HMAC pseudonym](0032-a-findable-identity-is-keyed-by-a-versioned-hmac-pseudonym.md).
  How an identity used as a key stays out of the stores without becoming unfindable, what a
  pseudonym looks like on disk, and why re-keying after a new secret is the consumer's command.
- [0033 — A command handler may read a read model for input to its one aggregate](0033-a-command-handler-may-read-a-read-model-for-input.md).
  When a handler may read a value another aggregate owns, through which interface, and why not by
  sending a query through `ISender`.
- [0034 — An analyzer rule refuses a command handler a way to dispatch](0034-an-analyzer-rule-refuses-a-command-handler-a-way-to-dispatch.md).
  Why a nested command commits the outer command's changes early, and the `THSS0010` rule that
  refuses `ISender`, `IServiceProvider` and `IServiceScopeFactory` in a command handler.
- [0035 — A removal event may carry the pseudonyms it removes](0035-a-removal-event-may-carry-the-pseudonyms-it-removes.md).
  Why the event that announces a subject's erasure lists the pseudonyms of its mappings
  unencrypted, and what bounds that exception: the secret and the retention of messages and backups.
- [0036 — A mapping left behind by an erasure is repaired on read and swept](0036-a-mapping-left-behind-by-an-erasure-is-repaired-on-read-and-swept.md).
  How a mapping that an erasure's event did not reach is found through `IDataSubjectKeyCheck` and
  removed when it is next read or by a periodic sweep, and why not by a saga.
- [0037 — A key reader finds a key asynchronously, by default through its synchronous lookup](0037-a-key-reader-finds-a-key-asynchronously.md).
  Why `IDataSubjectKeyReader` gains `FindKeyAsync` as a default interface member, why serialization
  keeps the synchronous `FindKey`, and why the check does not recognize the PostgreSQL store instead.
- [0038 — Personal data in a state-stored aggregate's columns is crypto-shredded](0038-personal-data-in-state-columns-is-crypto-shredded.md).
  How a marked EF Core column is encrypted with its subject's key through a seam of Core, why a
  shredded column reads as its fallback, and why a marked column is never used to find a row.
- [0039 — An erased data subject is an expected failure, and its contracts live in Application](0039-an-erased-data-subject-is-an-expected-failure.md).
  Why the Gdpr contracts move into the Application package, why a command that writes for an erased
  subject ends in a `NotFound` failure a policy does not retry, and how binary personal data is
  carried.
- [0040 — A domain event carries the personal data its state needs, marked](0040-a-domain-event-carries-the-personal-data-its-state-needs.md).
  Why an aggregate's personal state cannot stay out of its events, why such a field is marked
  instead, and why the Gdpr package is for every aggregate whose state is personal.
- [0041 — The master key lives in a KMS and rotates there](0041-the-master-key-lives-in-a-kms-and-rotates-there.md).
  Why the key that wraps every data-subject key moves out of configuration into OpenBao Transit, how
  it is rotated and the stored keys re-wrapped without exposing them, and why a host outside
  development does not start without it.
- [0042 — An encrypted field's format is read forever, and written only once every reader knows it](0042-an-encrypted-field-is-read-forever-and-written-only-once-every-reader-knows-it.md).
  How the persisted form of an encrypted field changes: readers first and writers a release later,
  old forms read forever, an unknown or damaged field refused as a `JsonException`, and why a data
  subject's key never rotates while the master key does.
- [0043 — An analyzer rule requires a case in Apply for every raised event](0043-an-analyzer-rule-requires-a-case-in-apply-for-every-raised-event.md).
  Why an event an aggregate or child entity raises must be named in the root state's `Apply`, how
  an intended no-op is written as an explicit case, and the `THSS0011` rule that enforces it.
- [0044 — A retried policy skips the commands that already committed](0044-a-retried-policy-skips-the-commands-that-already-committed.md).
  How each command a policy decides gets a stable identity, why its mark commits with the command's
  own transaction, how long marks are kept, and why EF Core maps the table into the consumer's model.
- [0045 — Each store keeps its processed commands in a table of its own](0045-each-store-keeps-its-processed-commands-in-a-table-of-its-own.md).
  Why Marten's processed-command table is renamed in every host, so that a host running both stores
  on one database gets a schema EF Core's migrations and Marten's provisioning both accept.
- [0046 — A read model is rebuilt into a shadow while its projections are parked](0046-a-read-model-is-rebuilt-into-a-shadow-while-its-projections-are-parked.md).
  How a read model is rebuilt beside the live one and swapped in without downtime, why the
  aggregate's projections are parked behind a durable marker meanwhile instead of written twice, and
  what the EF Core helper refuses to swap.
- [0047 — A swapped shadow table keeps what the live table carried](0047-a-swapped-shadow-table-keeps-what-the-live-table-carried.md).
  Which properties of the live table the swapped-in shadow carries over and which the helper
  refuses, why generated columns are left to the database, why drift during the rebuild fails the
  swap, and how a rebuild gives up a lease it can no longer renew.
- [0048 — A held-back projection that cannot be applied is dead-lettered](0048-a-held-back-projection-that-cannot-be-applied-is-dead-lettered.md).
  Why a parked projection that fails for a reason other than a transient fault is moved to the
  dead-letter storage instead of stopping the drain, and why the drain, unlike the live path, does
  not retry it in process first.
- [0049 — A migration job runs the service's composition as a maintenance job](0049-a-migration-job-runs-the-services-composition-as-a-maintenance-job.md).
  Why processing messages is a choice of its own beside provisioning, what a maintenance job leaves
  to its services, and why Wolverine's warm-up role carries it rather than switching the durability
  agent off.
- [0050 — Pseudonym secrets are checked when the host starts](0050-pseudonym-secrets-are-checked-when-the-host-starts.md).
  Why `UseKeyedPseudonyms` no longer validates its secrets when it is called, how a service still
  refuses to start with bad ones, and why a maintenance job needs none.

### How the repository is kept honest

- [0007 — No `InternalsVisibleTo`](0007-no-internals-visible-to.md). Why tests go through the
  public surface only, and what that costs.
- [0008 — The public surface is a tracked file](0008-public-surface-is-a-tracked-file.md). Why a
  breaking change has to appear in the diff, since it never looks like one.
- [0009 — Project and package names are a tested convention](0009-project-names-are-tested.md).
  Why a file name gets a test, and why the projects *without* the prefix are guarded hardest.
- [0010 — One version for the family, derived from Git tags](0010-one-version-from-git-tags.md).
  Why our packages share a number, and why nothing is ever published from a laptop.
- [0011 — Every dependency version lives in one file](0011-central-package-management.md). Why
  transitive pinning is part of the decision rather than an extra.
- [0012 — Built-in asserts, no assertion library](0012-xunit-built-in-asserts.md). The one record
  here whose alternative genuinely reads better.
- [0013 — Tests run on the MTP mode of `dotnet test`](0013-tests-run-on-mtp-mode.md). Why the
  VSTest bridge had to go, and why the three xUnit packages move as one.
- [0023 — Dependencies released in step with .NET follow LTS releases only](0023-dotnet-aligned-dependencies-follow-lts-only.md).
  Why Dependabot no longer offers their major versions, and how the step to the next LTS is made.
- [0024 — Roslyn is never newer than the compiler of the pinned SDK](0024-roslyn-never-outruns-the-pinned-sdk-compiler.md).
  Why a Roslyn version the compiler cannot load silences the analyzer rather than failing the build.
- [0025 — A stable release promotes the public surface, and its number must match what changed](0025-a-stable-release-promotes-the-public-surface.md).
  What separates the shipped from the unshipped tracking file after 1.0, and how a breaking change
  is kept from going out as a minor or patch release.
- [0026 — A relaxed rule is scoped to its cause](0026-a-relaxed-rule-is-scoped-to-its-cause.md).
  Where an analyzer exception belongs — a scope's `.editorconfig` or the member itself — and why
  MSBuild's own warnings fail the build on CI only.
- [0051 — Pushes to `main` and releases are built on the home server](0051-main-and-releases-are-built-on-the-home-server.md).
  Why pull requests stay on GitHub, why a tag is built once and its tested packages are the ones
  published, and what keeps the server from running anything but `main` and tags.

## Format

One record per file, named `NNNN-kebab-case-title.md`, numbered in the order the records are
written rather than the order the decisions were made. Each record carries a title, a status, a
date, the context it was decided in, the decision itself, its consequences, and the alternatives
that were considered and rejected. `template.md` carries the empty form.

A status is `Proposed`, `Accepted`, or `Superseded by NNNN`. The date is the day the record was
written down. For a decision that was already in force when its record was written, that date is
later than the day the decision was taken.

Records are append-only. Once a record is accepted it is never rewritten, not even when the
decision is later reversed. A reversal is a new record that supersedes the old one, and the old one
keeps its original text so that the reasoning behind the reversal stays readable.
