# Erasure

This example removes a person's data for good — the case behind a request to be forgotten. It is
not soft deletion: the `DeleteReadingHandler` of [MixedPersistence](../../MixedPersistence/MixedPersistence/README.md)
marks a reading as deleted and keeps its stream, while this example leaves nothing of the person
in either store or in any read model.

The host runs two aggregates on two stores, against the same PostgreSQL database:

- `Patient` is state-stored on EF Core, the **main** store: one row in `patients`, plus one row per
  assigned reading in `patient_readings`. The patient owns the list of its readings, so it is the
  one place that knows what an erasure has to reach.
- `Reading` is event-sourced on Marten, the **ancillary** store: one stream per measurement.

## How a reading is recorded

`RecordReading` touches the patient only. `Patient.AssignReading` validates the value, hands out a
new `ReadingId` and raises `ReadingAssigned`. `RecordAssignedReadingPolicy`, an
`IDomainEventPolicy<ReadingAssigned>`, then sends `CreateReading`, whose handler starts the
reading's stream. A command handler never depends on more than one aggregate's repository
(`THSS0007`); the policy is what carries the work from one aggregate to the other, as decided in
[ADR 0028](../../../docs/architecture/0028-domain-event-policies-turn-an-event-into-commands.md).

## How a patient is erased

`ErasePatient` loads the patient, calls `Patient.Erase()` and then `IRepository.RemoveAsync`, as
decided in [ADR 0027](../../../docs/architecture/0027-an-aggregate-is-removed-through-its-repository.md).
The unit of work deletes the row in `patients` together with the patient's rows in `patient_readings`. The
`PatientErased` event raised before the removal is still published, and it names every reading the
patient owned.

`ErasePatientReadingsPolicy` turns `PatientErased` into one `EraseReading` per reading. Its handler
calls `Reading.Erase()` and `RemoveAsync`, which on Marten deletes the whole stream, history
included. The projections remove the patient and each reading from the read models when they
handle `PatientErased` and `ReadingErased`. Every step is idempotent: erasing a patient or a
reading that is already gone succeeds, so a retried message does no harm.

The erasure is therefore not atomic. The patient disappears with the command; its readings follow
shortly after, once the policy's commands have run. Recording a reading for an erased patient
fails with `patient.not_found`, because the patient that would hand out the reading's identity no
longer exists.

## Ordering, and the one gap left

Wolverine handles the events of one aggregate in order, so `CreateReading` for an earlier
`ReadingAssigned` has completed before `PatientErased`'s policy runs for the same patient. A reading
can only outlive its patient if `CreateReading` fails, is moved to the dead letters, and is
replayed by hand after the erasure. Whoever replays a dead letter has to check that its patient
still exists.

## What the erasure does not reach at once

Events travel through Wolverine's durable inbox and outbox, and their payload is stored there with
them. In this example `PatientRegistered` carries the name and `ReadingAssigned` and
`ReadingRecorded` carry the value, so both stay behind for a while after the erasure:

- The inbox keeps a handled message for seven days, the idempotency window Thessera fixes.
- A message that failed for good stays in the dead letters until it expires, after 30 days by
  default, as decided in [ADR 0029](../../../docs/architecture/0029-dead-letters-expire.md). A host
  sets its own retention through `CustomizeWolverine` and `Durability.DeadLetterQueueExpiration`.

That is the price of keeping the data inside the events. A host for which even that window is too
long has to keep personal data out of every event, which this example does not attempt.

## Read models

The projections keep both read models current, erasures included; nothing rebuilds them after a
mutation. Because a rebuild reads the stores, a rebuild also shows that nothing of an erased
patient survives there.

- The patient list is an EF Core table, `patient_list`, with its own `PatientListDbContext`.
- The reading list stays in memory.

Both are rebuilt without downtime by an `IStagedReadModelRebuilder` and its store's
`RebuildWithoutDowntimeAsync`, as decided in
[ADR 0046](../../../docs/architecture/0046-a-read-model-is-rebuilt-into-a-shadow-while-its-projections-are-parked.md).
The patient list is rebuilt by the migration job, before the service host starts
([ADR 0049](../../../docs/architecture/0049-a-migration-job-runs-the-services-composition-as-a-maintenance-job.md)).
A table survives the process, so a service that is already running keeps serving the old list until
the job swaps in the new one. The reading list lives only in memory, so the service rebuilds it when
it starts. The console menu rebuilds both. The
patient rebuilder fills a shadow table through `PostgresShadowTable<PatientListDbContext,
PatientListRow>` and swaps it in by renaming the tables; the reading rebuilder fills an in-memory
shadow and swaps the reference.

While a patient rebuild runs, `PatientRegistered` and `ReadingAssigned` are parked by the rebuild
gate instead of being projected, and the list query keeps serving the old table. Once the shadow
is swapped in, the parked projections are applied to it before the rebuild returns. Each row keeps
the version of the last event applied to it, so a parked event the rebuild already covered is
skipped rather than applied twice. Parking is per aggregate: the reading that `ReadingAssigned`
leads to is still projected at once, because no reading rebuild is running.

Menu item 6 starts the rebuild and holds it just before the swap. Register a patient or record a
reading meanwhile: the patient list stays as it was, the reading list does not. Choosing 6 again
releases the swap, and the patient list then shows everything. The test
`ARebuild_KeepsServingTheOldPatientList_ParksItsProjections_AndAppliesThemAfterTheSwap` walks the
same steps. The hold is not part of the patient rebuilder, which stays as you would write it:
`ErasureApplication` registers `SwapHoldingRebuilder`, a decorator, in its place for the
demonstration.

## Running it

Prerequisites: refresh `C:\temp\thessera-local-feed`, have PostgreSQL available, and optionally set
`THESSERA_EXAMPLE_POSTGRES`. Run with `dotnet run --project Examples\Erasure\Erasure` and test with
`dotnet test --project Examples\Erasure\Erasure.Tests`.

[ErasureWithMessaging](../ErasureWithMessaging/README.md), next to this one, carries the erasure
to another service over RabbitMQ.
