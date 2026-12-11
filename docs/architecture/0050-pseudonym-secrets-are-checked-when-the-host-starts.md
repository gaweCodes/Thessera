# 0050 — Pseudonym secrets are checked when the host starts

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

`UseKeyedPseudonyms` built its `IPseudonymizer` while the composition was being wired, so a missing,
malformed or duplicated secret threw from the call itself. A migration job runs the service's own
composition as a maintenance job — see
[0049](0049-a-migration-job-runs-the-services-composition-as-a-maintenance-job.md) — and so had to
be handed the pseudonym secrets although it computes no pseudonym. A job that only provisions schema
and broker topology then held secrets it never needs, and an operator had to grant them to a process
that has no use for them.

When `UseKeyedPseudonyms` is called, the host role is not yet final: `RunAsMaintenanceJob()` may
follow in the same callback. The call cannot decide by itself whether the secrets are needed.

## Decision

The secrets are checked when the host starts, not when `UseKeyedPseudonyms` is called, and a
maintenance job does not check them.

- `UseKeyedPseudonyms` still rejects `null` at once, and copies the secrets it is handed, so a later
  change to the caller's dictionary does not reach the host.
- `IPseudonymizer` is registered as a singleton built on first resolution; the validation in
  `HmacPseudonymizer.Create` is unchanged and still throws `ArgumentOutOfRangeException` for a
  version below one and `ArgumentException` for every other fault.
- The internal `PseudonymSecretsCheck`, a startup check in the phase before the hosted services
  start, resolves the pseudonymizer and so fails the start of a service whose secrets are wrong. It
  reads `IWiringSnapshot.RunsAsMaintenanceJob` when it runs and does nothing in a maintenance job.

Not handing a job the secrets follows the principle of least privilege — Saltzer and Schroeder, "The
Protection of Information in Computer Systems" (Proceedings of the IEEE, 1975): every program should
operate with the least set of privileges necessary to complete its job. Checking at start rather
than on first use keeps the failure early and visible, as Shore, "Fail Fast" (IEEE Software, 2004),
asks for, and as Nygard, *Release It!*, describes among the stability patterns under the same name;
a service with bad secrets still refuses to start instead of failing on its first request. The shape
is the one .NET already uses for options: `OptionsBuilder<TOptions>.ValidateOnStart()` defers
validation from registration to host start.

It deliberately departs from the *Framework Design Guidelines* advice to validate the arguments of a
public member when it is called; we are not certain of the section, so we cite it without one. Only
`null` is still validated at the call. The content of the secrets is a deployment concern whose
relevance depends on a host role decided later, so the check moves to the point where that role is
known.

## Consequences

- A migration job wires the service's composition unchanged and may pass no secrets at all; it
  starts as long as nothing in it resolves `IPseudonymizer`.
- A job that does compute pseudonyms — for example a rebuild whose projection keys by one — needs
  the secrets as before. Without them it fails when the pseudonymizer is first resolved, with the
  same exception a service gets at start, not at start itself.
- A service with wrong secrets still fails before it handles anything, but now when the host starts
  rather than inside the configure callback. A test that expected the throw from
  `UseKeyedPseudonyms` has to start the host, or resolve `IPseudonymizer`, to see it.
- The signature of `UseKeyedPseudonyms` and the exception types are unchanged; the public surface
  does not move.
- Unchanged: the master-key check. A job reads data keys and needs the master key, as decided in
  [0049](0049-a-migration-job-runs-the-services-composition-as-a-maintenance-job.md).

## Alternatives considered

- **Skip `UseKeyedPseudonyms` in the job.** Rejected: the job would no longer run the service's
  composition, and keeping two compositions in step is what 0049 set out to avoid.
- **Pass placeholder secrets to the job.** Rejected: the job still needs something that looks like a
  secret, and a placeholder that passes validation is a valid secret in all but name.
- **Validate lazily, on first use only.** Rejected: a service with wrong secrets would start and fail
  on the first command that pseudonymizes, which is the late failure fail-fast argues against.
- **Wrap the validation errors in an exception of Thessera's own.** Rejected: the existing argument
  exceptions name the faulty version and are what callers already handle; a new type would change
  the contract for no gain.
