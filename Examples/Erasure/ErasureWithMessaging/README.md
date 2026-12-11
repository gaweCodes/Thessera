# ErasureWithMessaging

This example carries the erasure of [Erasure](../Erasure/README.md) across a service boundary. A
person's data rarely lives in one service: once another service keeps something about the person,
erasing them in one place is not enough, and the other service has to hear of it and erase its own
copy.

Three projects make up the example:

- `ErasureWithMessaging` is the **patients** context — the domain of Erasure, unchanged — plus the
  composition root that starts both services.
- `ErasureWithMessaging.Care` is the **care** context: a service of its own, with its own database
  (the patients database's name plus `_care`) and its own RabbitMQ queue. It keeps one `CarePlan`
  per patient, keyed by the patient's id, holding the notes the care team writes.
- `ErasureWithMessaging.Contracts` holds the integration events both share.

Both services run in one process only so the example starts with one command; they share nothing
but the broker and the contracts.

## What crosses the broker

The patients context publishes two integration events, mapped from its domain events:

- `PatientRegisteredIntegrationEvent` on the topic `patients.patient-registered`.
- `PatientErasedIntegrationEvent` on the topic `patients.patient-erased`.

Both carry the patient's id and nothing else. The name stays in the patients context and the
readings never leave it, because whatever is published is copied into every subscriber — into its
store, its inbox and, if handling fails, its dead letters — and every copy would have to be erased
again. A key the other side can look up is all a contract needs to name a person.

## How the care context follows

`PatientEventsConsumer` turns each integration event into a command of the care context:
`OpenCarePlan` on registration, `EraseCarePlan` on erasure. `EraseCarePlan` calls `CarePlan.Erase()`
and `IRepository.RemoveAsync`, as decided in
[ADR 0027](../../../docs/architecture/0027-an-aggregate-is-removed-through-its-repository.md), which
deletes the row in `care_plans` together with the note in it.

The broker delivers at least once, so both commands are idempotent: opening a plan that exists and
erasing one that is gone both succeed. A command that fails for any other reason makes the
consumer throw, so the message is retried and, if it keeps failing, dead-lettered rather than
silently dropped. From then on, writing a care note for the erased patient fails with
`care-plan.not_found`.

The erasure is even less atomic than in Erasure: the care plan disappears only once the event has
crossed the broker. The patients context does not wait for it, and does not know who is listening.
That is the point of publishing — and the reason every subscriber that keeps personal data has to
subscribe to `patients.patient-erased` too.

## What the erasure does not reach at once

Inside the patients context, everything Erasure says about the inbox and the dead letters holds
unchanged. Across the broker, two more places hold a message for a while:

- The care context's durable inbox keeps every handled integration event for seven days. They carry
  the patient's id only.
- A message the care context fails to handle for good is dead-lettered into the care context's own
  Wolverine dead-letter table, not into the broker
  ([ADR 0030](../../../docs/architecture/0030-integration-events-dead-letter-into-the-message-store.md)).
  It expires there like any other dead letter
  ([ADR 0029](../../../docs/architecture/0029-dead-letters-expire.md)), and the care host's
  `thessera-dead-letters` health check reports it until then.

## Running it

Prerequisites: refresh `C:\temp\thessera-local-feed`, have PostgreSQL and RabbitMQ available, and
optionally set `THESSERA_EXAMPLE_POSTGRES` and `THESSERA_EXAMPLE_RABBITMQ`. The care context's
migration job creates its database if it is missing, so the PostgreSQL user needs the right to create
one. Run with `dotnet run --project Examples\Erasure\ErasureWithMessaging` and test with
`dotnet test --project Examples\Erasure\ErasureWithMessaging.Tests`.
