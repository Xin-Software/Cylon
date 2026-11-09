# Work executions

A `WorkExecution` records one attempt by one work actor.
Its identity, item link, executor link, attempt number, start time, and agent metadata remain fixed.

## Start an attempt

```csharp
var result = item.StartExecution(executor, dependencies, provider, model, context);
```

Import `Cylon.Domain.WorkExecutions` to use the extension methods.
Each operation returns `Result<(WorkItem, WorkExecution, Event[])>`.
Start requires a `Ready` or `Rejected` item without an execution or pending review.
The executor must be active and match the context actor.
Supply every declared dependency exactly once.
All dependencies must exist and be `Done`, including dependencies in other trees.
Start rejects extra dependency items.

Agent attempts require the actual provider and model, not profile defaults.
Human attempts require null provider and model values.
The execution and started event retain their metadata after actor or profile changes.

Start sets `InProgress`, increments `AttemptCount`, and stores `CurrentExecutionId`.
It emits `WorkExecutionStarted` and `WorkItemExecutionStarted`, in that order.

## Complete an attempt

```csharp
var result = item.CompleteExecution(execution, executor, outcome, summary, context);
```

The outcome must be `Succeeded`, `Failed`, or `Abandoned`.
The summary must contain non-whitespace text.
Only the owning executor, with the matching context actor and recorded kind, can complete the attempt.
Deactivation prevents starts but permits the owner to settle an existing attempt.
The item's current execution reference and attempt number must match the execution.
The item must remain `InProgress`.

Every outcome sets `AwaitingReview`.
`CurrentExecutionId` remains present until review because it identifies the attempt awaiting review.
Completed executions reject further completion.
No new attempt can start before review.
No current public operation sets `Done`.

Completion emits `WorkExecutionCompleted` and `WorkItemExecutionCompleted`, in that order.
The events retain actor, version, time, attempt links, outcome, and summary.
Execution events also retain the actual agent metadata.

## Safety and storage

Both operations validate all expected failure conditions before they change existing aggregates.
Completion prepares both next states before it applies either state.
Failure returns no aggregates or events and leaves both states unchanged.
Each aggregate increases its version once per loaded instance.
Times cannot move backwards.
Versions and attempt numbers cannot overflow.

The application must save the item, execution, and events within one database transaction.
It must protect dependency completion and executor activity during the start transaction.
Domain prevalidation does not protect database writes or concurrent commands.

`Block`, `Cancel`, and `Unblock` reject items with active executions or pending reviews.
An item-only status change would leave an execution running or discard its required review.
These guards prevent that inconsistency without inventing cross-aggregate cancellation or review behavior.

## Hydration

`WorkExecution.New` restores stored state and emits no events:

```csharp
WorkExecution.New(id, workItemId, executorId, executorKind, attemptNumber,
    provider, model, version, startedAt, completedAt, outcome, summary);
```

Open attempts require null completion time, outcome, and summary.
Completed attempts require all three fields together and a time at or after their start.

`WorkItem.New` now requires two final arguments after `updatedAt`: `currentExecutionId` and `attemptCount`.
New items use null and zero.
`InProgress` and `AwaitingReview` require a nonempty execution reference and a positive attempt count.
Other statuses require a null execution reference and preserve their nonnegative historical attempt count.

## Review an attempt

Import `Cylon.Domain.WorkReviews` to use the review operations.
Every completed attempt must be reviewed once while its item is `AwaitingReview`.
The operation requires the matching current execution, item, attempt number, and an active reviewer.
The reviewer may be the executor.
The review records `IsSelfReview` for audit.

For a succeeded execution, `ReviewSuccessfulExecution` requires one result for every criterion.
It stores immutable criterion snapshots with each result.
All passing results approve the item and move it to `Done`.
Any failed result rejects the item and moves it to `Rejected`.

For a failed or abandoned execution, `ReviewFailedExecution` requires a cause, recommendation, and recovery decision.
`Retry` moves the item to `Ready`.
`Unresolved` moves it to `Blocked` and requires a reason.
`Cancel` moves it to `Cancelled` and requires a reason.
`Decompose` fails until one atomic operation can create recovery children and prerequisite links.
Failure reviews cannot move an item to `Done`.

Review operations return `Result<(WorkItem, WorkReview, Event[])>`.
They prepare the review and item changes before mutating either aggregate.
They clear `CurrentExecutionId` only after a valid review is prepared.
They emit `WorkReviewRecorded` and `WorkItemReviewRecorded`.
Criterion edits fail during execution and pending review.
