# Failure recovery decomposition

Use coordinated recovery when a completed failed or abandoned attempt has a clear resolution and complete child specifications.
Ordinary failure review still rejects `Decompose`.
Ordinary decomposition still rejects pending reviews.

## Domain API

Import `Cylon.Domain.WorkReviews` and `Cylon.Domain.WorkItems`.

```csharp
var result = item.ReviewFailedExecutionAndDecompose(
    execution, cause, recommendation, recoveryReason, resolutionIsClear,
    childSpecifications, hierarchy, context);
```

The operation returns `Result<(WorkItem, WorkReview, WorkItem[], Event[])>`.
The legacy overload requires an active reviewer who matches the mutation actor.
The caller overload requires caller attribution and does not check reviewer identity.
Use a domain `MutationContext.ForCaller(attribution, time)` for this overload.
The review claim stays separate from execution start and completion claims.
Recovery does not change the execution's provider or model snapshots.
New caller reviews do not infer self-review from kind or label.
They leave `IsSelfReview` null, which does not establish reviewer independence.
Caller kinds and optional labels grant no permissions.
The execution must match the item's pending review, item ID, and attempt number.
The review time must not precede either aggregate's latest change.

Set `resolutionIsClear` only when the recommendation describes a known repair.
The domain requires this explicit confirmation because it cannot judge the meaning of free text.
Supply nonblank cause, recommendation, and recovery reason.
Supply at least one child specification.
Every child must identify the reviewed item as its direct parent.
Child IDs must be new and unique.
Child prerequisites can reference siblings or existing items.
Every recovery child inherits the reviewed item's optional plan identity.
The authoritative hierarchy rejects dependencies that cross plan boundaries.

## Atomic outcome

The operation prepares every child, the final parent state, and the immutable review before it applies any change.
It validates the authoritative hierarchy against the original parent.
It checks containment cycles, prerequisite cycles, and combined completion deadlocks against the complete proposed graph.
Every recovery dependency must stay within the same plan.
Parent-to-child prerequisites remain valid.
Child-to-parent waits and transitive completion deadlocks fail.
Validation failure returns no aggregates or events and leaves the parent and execution unchanged.

The parent becomes `Ready` and clears its pending execution reference.
Its content, verification criteria, attempt count, and existing prerequisites remain unchanged.
The operation appends every recovery child ID to the parent's explicit prerequisites.
Each child starts in `Backlog`, with version 1, no execution reference, and zero attempts.
Each child creation event preserves the parent's optional plan identity.
The failed or abandoned execution remains unchanged.

The parent cannot restart until every declared prerequisite is `Done`.
Cancelled children do not satisfy these execution prerequisites.
Containment alone does not enforce this execution restriction.

The review records `Failed`, `Decompose`, the failure details, and the exact ordered recovery child IDs.
`WorkReview.RecoveryChildIds` and `WorkReviewRecorded.RecoveryChildIds` return defensive copies.
Hydration accepts the optional final argument `WorkItemId[]? recoveryChildIds = null` in `WorkReview.New`.
Decomposition reviews require nonempty, distinct child IDs and a nonblank reason.
Other review decisions reject recovery child IDs.

## Audit and persistence boundary

The operation returns events in this order:

1. `WorkReviewRecorded`.
2. `WorkItemReviewRecorded`.
3. `WorkItemDecomposed`.
4. One `WorkItemCreated` for each child, in specification order.
5. `WorkItemDependenciesChanged`, with complete old and new prerequisite snapshots.

Every event uses the supplied caller attribution or legacy actor and operation time.
All parent events use the same final version.
The operation follows the existing one-increase-per-loaded-parent version rule.

Load the authoritative inventory and all items from protected storage, not from client-provided item lists.
Persist the review, children, parent, and ordered audit events in one transaction.
Storage must enforce one review per execution and protect concurrent item and graph changes.
Domain validation does not provide database rollback or authenticate the caller.
