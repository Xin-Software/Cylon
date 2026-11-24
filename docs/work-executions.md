# Work executions

A `WorkExecution` records one attempt with immutable start attribution.
Its identity, item link, attempt number, start time, provider, and requested model remain fixed.
Cylon can record the actual model for a routed attempt while it is open or at completion.
Completion records separate attribution and never replaces the start claim.
Caller claims do not identify or authenticate an executor.
The `human` and `agent` kinds and optional labels grant no permissions.

The domain, execution application commands, and SQLite execution storage support caller attribution.
HTTP start and completion routes use caller claims, and history preserves both action claims.
Start requires explicit agent metadata and never loads actors or profiles.
Completion accepts a separate caller claim and supports current legacy attempts without actors.
HTTP review routes use a separate caller claim without loading actors or profiles.
Review history preserves legacy reviewer IDs and self-review values.
New reviews leave `reviewerId` and `isSelfReview` null.

## Start an attempt

```csharp
var attribution = CallerAttribution.CreateCaller(AttributionKind.Agent, "copilot").ToValueOrThrow();
var context = MutationContext.ForCaller(attribution, DateTimeOffset.UtcNow);
var result = item.StartExecution(dependencies, provider, model, context);
```

Import `Cylon.Domain.WorkExecutions` to use the extension methods.
Each operation returns `Result<(WorkItem, WorkExecution, Event[])>`.
Start requires a `Ready` or `Rejected` item without an execution or pending review.
The context must contain caller attribution and a valid time.
The caller operation requires no actor or profile lookup.
Supply every declared dependency exactly once.
All dependencies must exist and be `Done`, including dependencies in other trees.
Start rejects extra dependency items.

For an agent attempt, supply the actual provider and model when known.
Use `unknown` for unavailable values.
Human attempts require null provider and model values.
The execution and started event retain the supplied metadata without changes.

Start sets `InProgress`, increments `AttemptCount`, and stores `CurrentExecutionId`.
It emits `WorkExecutionStarted` and `WorkItemExecutionStarted`, in that order.

## Complete an attempt

```csharp
var result = item.CompleteExecution(execution, outcome, summary, completionContext);
```

The outcome must be `Succeeded`, `Failed`, or `Abandoned`.
The summary must contain non-whitespace text.
`completionContext` contains the completing caller's attribution and the completion time.
Any caller kind can complete the current attempt, including a legacy attempt.
Completion needs no actor, profile, or ownership lookup.
The item's current execution reference and attempt number must match the execution.
The item must remain `InProgress`.

Ordinary completion sets `AwaitingReview`.
A confirmed model mismatch sets `Blocked` with the completed execution still linked.
`CurrentExecutionId` identifies the attempt awaiting review or mismatch recovery.
Completed executions reject further completion.
An ordinary attempt requires review before a retry.
For a model mismatch, the user can authorize a fresh attempt.
Only an approved review sets `Done`.

Completion emits `WorkExecutionCompleted` and `WorkItemExecutionCompleted`, in that order.
The events retain the action attribution, version, time, attempt links, outcome, and summary.
Execution events also retain the actual agent metadata.
The completion event preserves both start and completion attribution.

## Legacy domain compatibility

The overloads with a `WorkActor executor` parameter preserve behavior for legacy domain callers.
They retain the old active-executor and ownership checks.
They share lifecycle, dependency, metadata, and completion rules with the caller operations.
The old hydration overload preserves stored executor fields and projects the known start kind as legacy attribution.
It uses no label and projects completed historical attribution as unknown.

`LegacyExecutorId` and `LegacyExecutorKind` contain stored historical values, or null for caller-only attempts.
The old `ExecutorId` and `ExecutorKind` accessors support legacy consumers only.
They throw when a caller-only attempt has no corresponding stored value.
Aggregate JSON keeps the legacy `ExecutorId` and `ExecutorKind` field names.
These adapters do not create actor IDs or derive labels.

## Safety and storage

Both operations validate all expected failure conditions before they change existing aggregates.
Completion prepares both next states before it applies either state.
Failure returns no aggregates or events and leaves both states unchanged.
Each aggregate increases its version once per loaded instance.
Times cannot move backwards.
Versions and attempt numbers cannot overflow.

The application must save every affected aggregate and event within one database transaction.
It must protect dependency completion during the start transaction.
Domain prevalidation does not protect database writes or concurrent commands.

`Block`, `Cancel`, and `Unblock` reject items with active executions or pending reviews.
An item-only status change would leave an execution running or discard its required review.
These guards prevent that inconsistency without inventing cross-aggregate cancellation or review behavior.

## Hydration

`WorkExecution.New` restores stored state and emits no events:

```csharp
WorkExecution.New(id, workItemId, startAttribution, attemptNumber,
    provider, model, version, startedAt, completedAt, outcome, summary, completionAttribution);

// The legacy overload preserves the stored executor fields.
WorkExecution.New(id, workItemId, executorId, executorKind, attemptNumber,
    provider, model, version, startedAt, completedAt, outcome, summary);
```

Open attempts require null completion time, outcome, summary, and completion attribution.
Completed attempts require all four fields together and a time at or after their start.
The attribution overload accepts optional legacy executor fields when restoring migrated historical records.

`WorkItem.New` now requires two final arguments after `updatedAt`: `currentExecutionId` and `attemptCount`.
New items use null and zero.
`InProgress` and `AwaitingReview` require a nonempty execution reference and a positive attempt count.
Other statuses require a null execution reference and preserve their nonnegative historical attempt count.

## Application commands and SQLite

Register the framework services, command handlers, audit handler, and SQLite persistence.
Register `UnitOfWorkMiddleware<,>` before `DispatchEventsMiddleware<,>`.
These commands require this pipeline for atomic state and audit writes.

```csharp
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkExecutions;

var context = MutationContext.ForCaller(
    new CallerAttribution(AttributionKind.Agent, "copilot", AttributionSource.Caller),
    DateTimeOffset.UtcNow);
var completionContext = MutationContext.ForCaller(
    new CallerAttribution(AttributionKind.Human, "operator", AttributionSource.Caller),
    DateTimeOffset.UtcNow);

await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
    new(itemId, actualProvider, actualModel, context));
await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
    new(itemId, executionId, outcome, summary, completionContext));
```

Import `Cylon.Application.Contracts.WorkExecutions` for these commands, `WorkExecutionOutcome`, and `WorkExecutionIdResponse`.
`itemId` and `executionId` are GUIDs for stored records.
Use the successful start response's `Id` as `executionId` when completing that attempt.
Import `Cylon.Application.Contracts` for the application `MutationContext` and attribution types.
Use `MutationContext.ForCaller` with caller attribution and the operation time.
The handlers reject missing contexts and legacy actor contexts with validation errors.
Both commands load the authoritative item without resolving actor or profile storage.
Start loads every declared dependency from the item store.
It requires completed dependencies.
Completion loads the authoritative execution and checks its item link, current reference, and attempt number.
A different caller can complete the current attempt, including a pending legacy execution.
Neither command accepts actor activity flags or dependency snapshots.
Start records the supplied provider and model without changing their values.
It never substitutes agent profile defaults.
Human starts require null provider and model.

`CreateAgentProfileCommand(Name, Provider, Model, Context)` provisions an immutable profile.
`CreateWorkActorCommand(DisplayName, ProfileId, Context)` provisions an active actor.
Import `Cylon.Application.Contracts.WorkActors` for these provisioning commands.
`ProfileId` accepts a nullable GUID.
The commands return `AgentProfileIdResponse` and `WorkActorIdResponse`, respectively.
A null profile creates a human actor.
An existing profile creates an agent actor.
Both commands persist their aggregate and factory event within one transaction.
These legacy provisioning commands remain separate from execution commands.
Execution callers do not need provisioning.

`AddSqlitePersistence` registers `IStore` instances for executions, items, actors, profiles, and immutable reviews.
The stores validate hydration, loaded-instance provenance, identity, and version.
Execution updates record model evidence while the attempt is open or record completion.
Updates use version-plus-payload compare-and-swap.
Unchanged repeated saves are no-ops.
Execution snapshots preserve all identity, model, timing, outcome, and summary fields.
Execution snapshots also preserve separate start and completion attribution.
Caller-only executions store null legacy executor fields.
Completed execution rows reject updates.
All execution rows reject deletes and replacement inserts.
These triggers cannot protect against privileged schema changes or file access.

Schema version 2 adds execution, actor, and profile tables with foreign keys.
The execution table also enforces one execution per item attempt.
The version 1 upgrade preserves item and audit rows.
Schema version 3 adds immutable reviews and enforces one review per execution.
The version 2 upgrade preserves all existing rows and audit entries.
Empty version 0 files initialize and upgrade within one transaction.
Version 0 files with existing tables fail because they lack metadata.
Unsupported versions fail without changes.
The initializer also rejects supported versions with missing tables, required columns, uniqueness, foreign keys, or safety triggers.
It validates the declared source schema before each upgrade.
Schema version 8 makes `work_executions.executor_id` nullable and removes its actor foreign key.
It preserves the work-item foreign key, attempt uniqueness, execution triggers, and historical execution rows.
It preserves audit sequence values, pending reviews, and agreed plan revisions.
The migration validates execution work-item references before commit.
History reads restore caller claims without actor or profile lookups.
Execution, item, and audit changes roll back together on failure, exception, cancellation, or later event-handler failure.
Direct store writes remain a trusted boundary and do not create audit entries automatically.

Import `Cylon.Application.Contracts.WorkReviews` for review commands, responses, criterion inputs, and recovery enums.

```csharp
var reviewContext = MutationContext.ForCaller(
    new CallerAttribution(AttributionKind.Agent, "quality reviewer", AttributionSource.Caller),
    DateTimeOffset.UtcNow);
await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
    new(itemId, executionId, criterionResults, reviewContext));
await bus.SendAsync<RecordFailedWorkReviewCommand, WorkReviewIdResponse>(
    new(itemId, executionId, recovery, cause, recommendation, reason, reviewContext));
```

The item, execution, and criterion IDs are GUIDs.
`criterionResults` contains contract `WorkReviewCriterionInput` values.
`recovery` uses the contract `WorkRecoveryDecision` enum.
Both handlers load the authoritative item and execution without resolving a reviewer actor.
The success handler also loads the complete authoritative hierarchy inside the transaction.
Caller-attributed review operations do not compare caller identity with execution attribution.
They determine the verdict from criterion results and preserve nullable legacy review fields.
Legacy domain overloads retain their historical active-reviewer checks.
Neither command accepts a verdict, actor snapshot, hierarchy inventory, or selected child subset.
The transaction persists the review, item update, and both audit events together.
Legacy reviews preserve criterion descriptions, methods, hints, results, recovery details, and their historical self-review claim.
New caller reviews leave that historical claim null.
Duplicate execution reviews fail without partial writes.
The basic failure-review command rejects `Decompose`.
Use the combined recovery command when the resolution needs new child prerequisites:

```csharp
await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(
    new(itemId, executionId, cause, recommendation, reason, true, childSpecifications, reviewContext));
```

The handler loads the authoritative item, failed or abandoned execution, and complete hierarchy.
It generates new child IDs and invokes `ReviewFailedExecutionAndDecompose`.
The transaction inserts children, saves parent prerequisites, inserts the review, and appends all domain events.
The caller attribution is stored separately from execution start and completion claims.
Use the successful response's `Id` to load the review and read its immutable `RecoveryChildIds`.
`childSpecifications` contains contract `WorkItemChildSpecification` values from `Cylon.Application.Contracts.WorkItems`.
Each child specification uses GUID identities, contract enums, and contract verification criteria.
Unfinished child prerequisites block parent execution until each child receives an approved review and reaches `Done`.
See [work item auditing](work-item-auditing.md) for persistence ordering, legacy payload handling, and rollback guarantees.

Import `Cylon.Application.Contracts.WorkItems` for the item path commands and their supporting DTOs and enums.
`MarkWorkItemReadyCommand(WorkItemId, Context)` moves a new item from `Backlog` to `Ready`.
`SetWorkItemVerificationCriteriaCommand(WorkItemId, VerificationCriteria, Context)` records criteria through the domain intent.
`SetWorkItemDependenciesCommand(WorkItemId, Dependencies, Context)` validates dependencies against the complete stored hierarchy.
`CancelWorkItemCommand(WorkItemId, Reason, Context)` cancels an item without an active execution or pending review.
These commands accept GUID item IDs and the contract mutation context.
Dependencies use GUID arrays, and verification criteria use contract `VerificationCriterion` arrays.
Each command accepts an optional final `int? ExpectedVersion = null` and returns `WorkItemIdResponse`.
These handlers save the loaded item and publish its domain events within the transaction.
See [work item auditing](work-item-auditing.md) for atomic decomposition and hierarchy storage contracts.

## Review an attempt

Import `Cylon.Domain.WorkReviews` to use the review operations.
Every completed attempt must be reviewed once while its item is `AwaitingReview`.
Every review requires the matching current execution, item, and attempt number.
Caller reviews do not require a registered reviewer.
Legacy review overloads preserve historical reviewer and self-review claims.
New caller reviews leave `IsSelfReview` null.
Null means unknown, not verified independent review.
Equal kinds or labels do not establish self-review or independence.

```csharp
item.ReviewSuccessfulExecution(execution, criterionResults, hierarchy, reviewContext);
item.ReviewFailedExecution(execution, recovery, cause, recommendation, reason, reviewContext);
```

These domain examples require a domain caller mutation context.
The legacy overloads take an additional `WorkActor reviewer` argument.

For a succeeded execution, `ReviewSuccessfulExecution` requires one result for every criterion.
It stores immutable criterion snapshots with each result.
All passing results permit approval only when the authoritative hierarchy confirms closed child branches.
Open children prevent approval and preserve the pending review.
Done child branches must contain no open descendants.
Cancelled children close their branches.
See [work item decomposition](work-item-decomposition.md) for hierarchy loading and completion rules.
Any failed result rejects the item and moves it to `Rejected`.

For a failed or abandoned execution, `ReviewFailedExecution` requires a cause, recommendation, and recovery decision.
`Retry` moves the item to `Ready`.
`Unresolved` moves it to `Blocked` and requires a reason.
`Cancel` moves it to `Cancelled` and requires a reason.
`Decompose` uses `ReviewFailedExecutionAndDecompose` to create recovery children and prerequisite links atomically.
The ordinary failure review rejects this decision.
Failure reviews cannot move an item to `Done`.
All item content changes and normal decomposition reject active executions and pending reviews.

Review operations return `Result<(WorkItem, WorkReview, Event[])>`.
They prepare the review and item changes before mutating either aggregate.
They clear `CurrentExecutionId` only after a valid review is prepared.
They emit `WorkReviewRecorded` and `WorkItemReviewRecorded`.
Criterion edits fail during execution and pending review.
Storage must enforce one review per execution and compare-and-swap the pending item state in the same transaction.

## HTTP lifecycle routes

The local API exposes start, model evidence, completion, review, recovery, and history routes.
Every lifecycle write requires JSON and exactly one matching `Origin`, independently of caller claims or `X-Cylon-Client`.
Every existing-item mutation requires the item's current quoted version in `If-Match`.
Start, model evidence, completion, and all three review routes require root `attribution`.
These routes ignore `X-Cylon-Client` and do not look up actors or profiles.
Agent starts require nonblank `provider` and `model` values.
The server stores the provider and model at execution start.
Routed attempts also store the requested model.
Record an actual model when harness evidence becomes available during an open routed attempt or at completion.
Completion freezes the execution record.
Human starts may omit `provider` and `model`, or send both as null.
Human starts reject non-null `provider`, `model`, or `requestedModel`.
Use `PUT /api/work-items/{id}/executions/{executionId}/model` with `actualModel` to record evidence for an open routed attempt.
Completion accepts `outcome`, a nonblank `summary`, optional `actualModel`, and a separate caller claim.
Set `modelMismatch` when harness evidence confirms a different model for the routed attempt.
For recovery, use the model mismatch route to choose review of the same attempt or a fresh attempt.
Any caller can complete the current attempt, including a pending legacy attempt.
The current execution, item, and attempt must match.
Successful review accepts `criterionResults`.
Failure review accepts `recoveryDecision`, `cause`, `recommendation`, and an optional `recoveryReason`.
Use the separate recovery endpoint for `Decompose`.
The recovery endpoint creates the review, children, prerequisite links, and events atomically.
The review claim stays separate from execution start and completion claims.
Missing or invalid attribution returns `400 invalid_attribution`.
Obsolete actor identity fields return `400 legacy_attribution_not_supported`.

`GET /api/work-items/{id}/executions` returns the ordered attempt history.
Each history item keeps nullable legacy executor fields and separate start and completion attribution.
An open attempt has null completion attribution.
An old completed attempt without a completion claim uses unknown legacy attribution.
`GET /api/work-items/{id}/reviews` returns reviews with immutable criterion and recovery snapshots.
Review history keeps nullable legacy reviewer and self-review fields beside `reviewAttribution`.
New reviews use caller attribution and return null legacy reviewer and self-review values.
Legacy reviews retain their stored reviewer IDs and historical self-review values.
History reads return 404 when the work item does not exist.
All lifecycle writes use the command bus and SQLite unit of work.
Stale item versions return 412.
Validation errors return 400, and business-rule conflicts return 409.
See [Local work item HTTP API](local-work-item-api.md) for request examples and error details.

An agent start request uses this shape:

```json
{
  "provider": "example-provider",
  "model": "example-model",
  "attribution": {
    "kind": "agent",
    "label": "build worker"
  }
}
```

A human start may omit `provider` and `model`:

```json
{
  "attribution": {
    "kind": "human",
    "label": "operator"
  }
}
```

Completion supplies its own attribution:

```json
{
  "outcome": "succeeded",
  "summary": "The attempt passed.",
  "attribution": {
    "kind": "human",
    "label": "operator"
  }
}
```
