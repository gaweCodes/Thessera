### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
THSS0011 | Thessera.Design | Error | `RaiseEvent` whose event type has no case in the `Apply` of the root aggregate state that folds it.
THSS0012 | Thessera.Design | Warning | Domain-event policy whose constructor takes a dependency other than a logger, through which `Decide` could decide different commands on a retry.
