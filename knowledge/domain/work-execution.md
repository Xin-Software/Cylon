---
type: Domain Aggregate
title: Work execution
description: WorkExecution records one immutable attempt identity and its final outcome.
resource: ../../src/Cylon.Domain/WorkExecutions/WorkExecution.cs
tags: [domain, work-executions, aggregate, lifecycle]
sources:
  - id: exec
    resource: ../../src/Cylon.Domain/WorkExecutions/WorkExecution.cs
    title: WorkExecution.cs
  - id: operations
    resource: ../../src/Cylon.Domain/WorkExecutions/WorkExecutionOperations.cs
    title: WorkExecutionOperations.cs
  - id: events
    resource: ../../src/Cylon.Domain/WorkExecutions/WorkExecutionEvents.cs
    title: WorkExecutionEvents.cs
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkExecutions/WorkExecutionTests.cs
    title: WorkExecutionTests.cs
  - id: hydration
    resource: ../../tests/Cylon.Tests.Domain/WorkExecutions/WorkExecutionHydrationTests.cs
    title: WorkExecutionHydrationTests.cs
  - id: persistence
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkExecutionStore.cs
    title: SqliteWorkExecutionStore.cs
  - id: integration
    resource: ../../tests/Cylon.Tests.Application/WorkExecutions/ExecutionCommandTests.cs
    title: ExecutionCommandTests.cs
  - id: contracts
    resource: ../../src/Cylon.Application.Contracts/WorkExecutions/WorkExecutionContracts.cs
    title: Execution commands and history contracts
  - id: history
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkExecutionReader.cs
    title: Ordered persisted execution history
---

# State

`WorkExecution` is a separate aggregate with `WorkExecutionId`, `WorkItemId`, and `ExecutorId` links.[^exec]
The ID wrappers require nonempty GUIDs.
The execution preserves `ExecutorKind`, `AttemptNumber`, `StartedAt`, `Provider`, and `Model` after creation.
Agent attempts require nonempty provider and model snapshots.
Use the literal `unknown` for each unavailable field and preserve each known field independently.
Unknown values do not block tracking or implementation.
Human attempts require null provider and model values.
Profile defaults cannot replace actual attempt metadata.

Open executions have null `CompletedAt`, `Outcome`, and `Summary`.
Completed executions require these three values together.
The summary must contain non-whitespace text.
The outcome must be `Succeeded = 10`, `Failed = 20`, or `Abandoned = 30`.
The completion time cannot precede the start.
Completed executions reject another completion.
The execution exposes no public mutation setters.

# Operations

`WorkExecutionOperations` exposes extension methods on `WorkItem`.[^operations]
Both methods return `Result<(WorkItem, WorkExecution, Event[])>`.

```csharp
item.StartExecution(executor, dependencies, provider, model, context);
item.CompleteExecution(execution, executor, outcome, summary, context);
```

Start requires `Ready` or `Rejected`, an active executor, and no current execution.
The executor ID must match `MutationContext.ActorId`.
Supply every declared dependency exactly once.
The supplied dependencies must all be `Done`.
Every supplied dependency must have the same optional plan ID as the work item.
The operation rejects extra, duplicate, missing, null, and unfinished dependencies.
Dependencies can belong to other trees.
The operation increments `AttemptCount` and stores `CurrentExecutionId`.
The item moves to `InProgress`.

Completion requires the actual owning executor and a matching mutation context.
The executor kind must match the recorded kind.
Deactivation prevents new attempts but does not prevent the owner from settling an existing attempt.
The item must remain `InProgress`.
The execution ID, item ID, and attempt number must match the item's current attempt.
Every outcome moves the item to `AwaitingReview`.
`CurrentExecutionId` remains present because it also identifies the pending review.
No retry can start before review clears that reference.
Review operations record a separate immutable WorkReview aggregate.
The item retains its current execution ID until a review records and clears the pending reference.

# Atomicity and versions

Completion prepares both validated states before it changes either aggregate.
An invalid second aggregate leaves both states unchanged.
Start validates the new execution before it changes the item.
Expected failures return no aggregates or events.
These guarantees cover synchronous domain operations, not database transactions.
The application must persist both aggregates and their events within one transaction.
It must also protect dependency reads and executor activity against concurrent changes.

Both aggregates increase their version only once per loaded instance.
Hydrated executions increase their stored version on completion.
Version and attempt overflow return validation errors.
Operation times cannot precede the item's latest update or the execution's start.

# Events

Start returns `WorkExecutionStarted`, then `WorkItemExecutionStarted`.[^events]
Completion returns `WorkExecutionCompleted`, then `WorkItemExecutionCompleted`.
Each event records its aggregate identity, actor, version, and occurrence time.
Execution events preserve item and executor links, executor kind, attempt number, and actual agent metadata.
Completion events also preserve the start time, completion time, outcome, and summary.
Item events preserve the execution link, executor link, attempt number, and lifecycle transition.
Item completion events also preserve the outcome and summary.
The event properties contain immutable scalar snapshots, not aggregate references.

# Hydration

`WorkExecution.New` accepts the complete stored state.[^hydration]

```csharp
WorkExecution.New(id, workItemId, executorId, executorKind, attemptNumber,
    provider, model, version, startedAt, completedAt, outcome, summary);
```

It validates identities, defined enums, actor metadata, positive attempts, nonnegative versions, and consistent completion metadata.
It does not emit events.
Use the start operation to create new attempts.

See [execution documentation](../../docs/work-executions.md) and [item lifecycle](/domain/work-item-status-lifecycle.md).

# Application persistence

`StartWorkExecutionCommand` accepts an item ID, explicit provider and model, and a mutation context.[^integration]
`CompleteWorkExecutionCommand` accepts item and execution IDs, outcome, summary, and mutation context.
Both handlers load the authoritative actor instead of accepting caller-supplied actor flags.
Both commands accept an optional expected item version.
HTTP callers must supply that version through `If-Match`.
Handlers check it before domain mutation within the transaction.
Start loads every declared dependency and requires an active actor.
Completion preserves the domain rule that a deactivated owner can settle an existing attempt.
The host must authenticate the context actor; an actor ID alone provides no authentication.

Schema version 2 adds execution, actor, and profile stores through `AddSqlitePersistence`.[^persistence]
The version 1 migration preserves existing item and audit rows.
The stores use the same [SQLite unit of work](/framework/unit-of-work.md).
Execution saves require loaded-instance provenance and compare the expected version and payload.
They permit completion changes only.
Completed rows reject updates, and all execution rows reject deletes or replacement inserts.
Actor and profile provisioning commands publish factory events within the same transaction.
Start and completion publish execution and item events within that transaction.
Direct store writes do not create audit records automatically.
Review commands use the same transaction boundary and preserve immutable review records.
Execution history returns persisted attempts ordered by attempt number.

[^exec]: WorkExecution.cs
[^operations]: WorkExecutionOperations.cs
[^events]: WorkExecutionEvents.cs
[^tests]: WorkExecutionTests.cs
[^hydration]: WorkExecutionHydrationTests.cs
[^persistence]: SqliteWorkExecutionStore.cs
[^integration]: ExecutionCommandTests.cs
