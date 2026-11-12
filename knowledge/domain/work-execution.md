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
  - id: caller-tests
    resource: ../../tests/Cylon.Tests.Domain/WorkExecutions/CallerExecutionTests.cs
    title: CallerExecutionTests.cs
  - id: persistence
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkExecutionStore.cs
    title: SqliteWorkExecutionStore.cs
  - id: integration
    resource: ../../tests/Cylon.Tests.Application/WorkExecutions/ExecutionCommandTests.cs
    title: ExecutionCommandTests.cs
  - id: application-callers
    resource: ../../tests/Cylon.Tests.Application/WorkExecutions/CallerExecutionCommandTests.cs
    title: Actor-free command persistence and history tests
  - id: application-guards
    resource: ../../tests/Cylon.Tests.Application/WorkExecutions/ExecutionHandlerGuardTests.cs
    title: Execution relationship and dependency guards
  - id: start-handler
    resource: ../../src/Cylon.Application/WorkExecutions/StartWorkExecutionHandler.cs
    title: Caller-attributed execution start handler
  - id: complete-handler
    resource: ../../src/Cylon.Application/WorkExecutions/CompleteWorkExecutionHandler.cs
    title: Caller-attributed execution completion handler
  - id: contracts
    resource: ../../src/Cylon.Application.Contracts/WorkExecutions/WorkExecutionContracts.cs
    title: Execution commands and history contracts
  - id: history
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkExecutionReader.cs
    title: Ordered persisted execution history
  - id: schema
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteDatabase.cs
    title: Execution schema migration
  - id: http-endpoints
    resource: ../../src/Cylon.Api/WorkExecutions/WorkExecutionEndpointRegistration.cs
    title: Caller-attributed execution HTTP routes
  - id: review-http
    resource: ../../src/Cylon.Api/WorkReviews/WorkReviewEndpointRegistration.cs
    title: Caller-attributed review HTTP routes
  - id: http-tests
    resource: ../../tests/Cylon.Tests.Api/WorkItemLifecycleApiTests.cs
    title: Execution lifecycle HTTP tests
  - id: openapi-tests
    resource: ../../tests/Cylon.Tests.Api/ApiDocumentationTests.cs
    title: Execution HTTP OpenAPI tests
---

# State

`WorkExecution` is a separate aggregate with `WorkExecutionId` and `WorkItemId` links.[^exec]
The ID wrappers require nonempty GUIDs.
The execution preserves `StartAttribution`, `AttemptNumber`, `StartedAt`, `Provider`, and `Model` after creation.
`CompletionAttribution` records a separate action and never replaces `StartAttribution`.[^caller-tests]
Caller claims do not identify or authenticate an executor.
`LegacyExecutorId` and `LegacyExecutorKind` preserve stored historical values.
Caller-only attempts leave both legacy fields null.
The old nonnullable `ExecutorId` and `ExecutorKind` accessors support legacy consumers only.
They throw when their corresponding legacy field is absent.
Aggregate JSON preserves the historical `ExecutorId` and `ExecutorKind` field names.
Agent attempts require actual, nonempty provider and model snapshots.
Human attempts require null provider and model values.
Profile defaults cannot replace actual attempt metadata.

Open executions have null `CompletedAt`, `Outcome`, `Summary`, and `CompletionAttribution`.
Completed executions require these four values together.
The summary must contain non-whitespace text.
The outcome must be `Succeeded = 10`, `Failed = 20`, or `Abandoned = 30`.
The completion time cannot precede the start.
Completed executions reject another completion.
The execution exposes no public mutation setters.

# Operations

`WorkExecutionOperations` exposes extension methods on `WorkItem`.[^operations]
Both methods return `Result<(WorkItem, WorkExecution, Event[])>`.

```csharp
item.StartExecution(dependencies, provider, model, context);
item.CompleteExecution(execution, outcome, summary, completionContext);
```

Caller operations require `MutationContext.ForCaller(attribution, now)`.
Start requires `Ready` or `Rejected` and no current execution.
Neither caller operation loads or checks an actor or profile.
Supply every declared dependency exactly once.
The supplied dependencies must all be `Done`.
Every supplied dependency must have the same optional plan ID as the work item.
The operation rejects extra, duplicate, missing, null, and unfinished dependencies.
Dependencies can belong to other trees.
The operation increments `AttemptCount` and stores `CurrentExecutionId`.
The item moves to `InProgress`.

Any caller can complete the current execution, including a pending legacy execution.
The completing caller can differ from the starting caller in kind and label.
The item must remain `InProgress`.
The execution ID, item ID, and attempt number must match the item's current attempt.
Every outcome moves the item to `AwaitingReview`.
`CurrentExecutionId` remains present because it also identifies the pending review.
No retry can start before review clears that reference.
Review operations record a separate immutable WorkReview aggregate.
The item retains its current execution ID until a review records and clears the pending reference.

# Partial rollout compatibility

Legacy overloads still accept an executor and legacy mutation context.
They retain legacy activity, context matching, and completion ownership checks for legacy domain callers.
They share the same lifecycle and dependency implementation with caller operations.
Execution application handlers now use caller operations without actor or profile stores.
SQLite execution storage now persists caller start and completion claims.
Caller-only attempts leave legacy executor fields null.
HTTP start and completion routes require root caller attribution and do not load actors or profiles.[^http-endpoints]
They use server time, current item versions, and the shared audited-request parser.
Their OpenAPI contract requires attribution and `If-Match`, but not `X-Cylon-Client`.[^openapi-tests]
History exposes separate action claims beside nullable legacy executor fields.[^http-tests]
HTTP reviews require caller attribution and do not load reviewer actors.
Review history keeps its separate claim beside nullable legacy reviewer and self-review fields.
Application review command tests use production actor-free execution handlers.
The schema-upgrade test keeps a legacy execution fixture for compatibility coverage.

# Atomicity and versions

Completion prepares both validated states before it changes either aggregate.
An invalid second aggregate leaves both states unchanged.
Start validates the new execution before it changes the item.
Expected failures return no aggregates or events.
These guarantees cover synchronous domain operations, not database transactions.
The application must persist both aggregates and their events within one transaction.
It must also protect dependency reads against concurrent changes.

Both aggregates increase their version only once per loaded instance.
Hydrated executions increase their stored version on completion.
Version and attempt overflow return validation errors.
Operation times cannot precede the item's latest update or the execution's start.

# Events

Start returns `WorkExecutionStarted`, then `WorkItemExecutionStarted`.[^events]
Completion returns `WorkExecutionCompleted`, then `WorkItemExecutionCompleted`.
Each event records its aggregate identity, action attribution or legacy actor, version, and occurrence time.
Execution events preserve item links, nullable historical executor fields, start attribution, attempt number, and actual agent metadata.
Completion events also preserve the start time, completion time, outcome, and summary.
`WorkExecutionCompleted` preserves separate completion attribution.
Item events preserve the execution link, executor link, attempt number, and lifecycle transition.
Item completion events also preserve the outcome and summary.
The event properties contain immutable scalar snapshots, not aggregate references.

# Hydration

`WorkExecution.New` accepts the complete stored state.[^hydration]

```csharp
WorkExecution.New(id, workItemId, startAttribution, attemptNumber,
    provider, model, version, startedAt, completedAt, outcome, summary, completionAttribution);

WorkExecution.New(id, workItemId, executorId, executorKind, attemptNumber,
    provider, model, version, startedAt, completedAt, outcome, summary);
```

The attribution overload also accepts optional legacy executor fields for historical hydration.
It validates identities, defined enums, attempt metadata, positive attempts, nonnegative versions, and consistent completion metadata.
Stored legacy fields require legacy start attribution with the same known role.
The legacy overload projects the stored executor kind with `source: legacy` and a null label.
It projects historical completion attribution as unknown legacy attribution.
It does not look up actors or derive labels.
It does not emit events.
Use the start operation to create new attempts.

See [execution documentation](../../docs/work-executions.md) and [item lifecycle](/domain/work-item-status-lifecycle.md).

# Application persistence

`StartWorkExecutionCommand` accepts an item ID, explicit provider and model, and a mutation context.[^integration]
`CompleteWorkExecutionCommand` accepts item and execution IDs, outcome, summary, and mutation context.
Both handlers require a caller context created with the contract `MutationContext.ForCaller` factory.[^start-handler][^complete-handler]
Missing contexts and legacy actor contexts return validation errors without storage writes.
Neither handler resolves actor or profile storage.[^application-callers]
Both commands accept an optional expected item version.
HTTP callers must supply that version through `If-Match`.
Handlers check it before domain mutation within the transaction.
Start loads every declared dependency from authoritative item storage.
Completion loads the execution and checks its item link, current reference, and attempt number.[^application-guards]
Any caller can complete the current execution, including a historical attempt without a stored actor.
The handlers preserve separate start and completion claims and the supplied provider and model.
Caller attribution does not authenticate a caller.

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
Schema version 8 makes `work_executions.executor_id` nullable and removes its actor foreign key.[^schema]
The work-item foreign key and unique item-attempt index remain.
The migration preserves historical IDs, payloads, metadata, reviews, and plan revisions.
Caller-only execution snapshots persist separate start and completion attribution.
Legacy payloads without attribution data retain their explicit legacy projection.
Store and history hydration do not read actor or profile records.

## HTTP start, completion, and history

Start and completion use `ReadAuditedRequestAsync` and the caller-aware `If-Match` OpenAPI helper.[^http-endpoints]
The shared parser rejects missing, malformed, and obsolete actor claims before command dispatch.
The endpoint creates caller context with the server `TimeProvider`.
Agent starts require nonblank provider and model snapshots.
Human starts accept omitted or null metadata and reject non-null values.
Completion requires its own caller claim and can differ from the start claim.
History keeps legacy executor IDs and kinds nullable.
It preserves legacy start roles with `source: legacy`.
Old completed attempts without a completion claim return unknown legacy completion attribution.
Caller-only attempts return null legacy executor fields and separate caller claims.[^http-tests][^openapi-tests]
Review routes use the shared audited-request parser and quoted item version.
Review history returns separate `reviewAttribution` and preserves legacy self-review claims.

[^exec]: WorkExecution.cs
[^operations]: WorkExecutionOperations.cs
[^events]: WorkExecutionEvents.cs
[^tests]: WorkExecutionTests.cs
[^hydration]: WorkExecutionHydrationTests.cs
[^caller-tests]: CallerExecutionTests.cs
[^persistence]: SqliteWorkExecutionStore.cs
[^schema]: SqliteDatabase.cs
[^integration]: ExecutionCommandTests.cs
[^application-callers]: CallerExecutionCommandTests.cs
[^application-guards]: ExecutionHandlerGuardTests.cs
[^start-handler]: StartWorkExecutionHandler.cs
[^complete-handler]: CompleteWorkExecutionHandler.cs
[^http-endpoints]: WorkExecutionEndpointRegistration.cs
[^http-tests]: WorkItemLifecycleApiTests.cs
[^openapi-tests]: ApiDocumentationTests.cs
