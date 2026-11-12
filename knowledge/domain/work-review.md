---
type: Domain Aggregate
title: Work review
description: WorkReview records one immutable review for a completed execution.
resource: ../../src/Cylon.Domain/WorkReviews/WorkReview.cs
tags: [domain, work-reviews, aggregate, lifecycle]
sources:
  - id: review
    resource: ../../src/Cylon.Domain/WorkReviews/WorkReview.cs
    title: WorkReview.cs
  - id: operations
    resource: ../../src/Cylon.Domain/WorkReviews/WorkReviewOperations.cs
    title: WorkReviewOperations.cs
  - id: events
    resource: ../../src/Cylon.Domain/WorkReviews/WorkReviewEvents.cs
    title: WorkReviewEvents.cs
  - id: recovery
    resource: ../../src/Cylon.Domain/WorkReviews/WorkRecoveryOperations.cs
    title: WorkRecoveryOperations.cs
  - id: successful-handler
    resource: ../../src/Cylon.Application/WorkReviews/RecordSuccessfulWorkReviewHandler.cs
    title: Caller-attributed successful review handler
  - id: failed-handler
    resource: ../../src/Cylon.Application/WorkReviews/RecordFailedWorkReviewHandler.cs
    title: Caller-attributed failed review handler
  - id: decomposition-handler
    resource: ../../src/Cylon.Application/WorkReviews/RecordFailedWorkReviewAndDecomposeHandler.cs
    title: Caller-attributed decomposition review handler
  - id: application-tests
    resource: ../../tests/Cylon.Tests.Application/WorkReviews/
    title: Actor-free review command tests
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkReviews/
    title: Work review tests
  - id: persistence
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkReviewStore.cs
    title: SQLite work review snapshots
  - id: history
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkReviewReader.cs
    title: Persisted review history
  - id: schema
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteDatabase.cs
    title: Review storage migration
  - id: http
    resource: ../../src/Cylon.Api/WorkReviews/WorkReviewEndpointRegistration.cs
    title: Caller-attributed review endpoints
  - id: http-tests
    resource: ../../tests/Cylon.Tests.Api/WorkItemLifecycleApiTests.cs
    title: Caller-attributed review API tests
---

# Review identity and state

`WorkReview` is a separate immutable aggregate.
It links the work item and execution, and it preserves optional legacy executor and reviewer IDs.
It records nullable `IsSelfReview`, caller review attribution, execution outcome, verdict, criterion snapshots, cause, recommendation, and recovery decision.
It also records the recovery reason, recovery child IDs, version, and review time.
The factory `WorkReview.New(...)` validates stored state and emits no events.

`WorkReview.New(...)` hydrates a legacy review with stored executor and reviewer IDs.
It preserves the stored self-review Boolean as a historical claim without rechecking identity equality.
`WorkReview.NewCaller(...)` creates a caller-attributed review with no reviewer ID or self-review claim.
It may preserve an execution's legacy executor ID but never invents an ID.

The factory accepts `WorkReviewCriterionResult[]`.
The optional final `WorkItemId[]? recoveryChildIds = null` argument preserves compatibility for reviews without recovery children.
`RecoveryChildIds` returns a defensive copy.
Decomposition hydration requires distinct, nonempty child IDs different from the reviewed item, and a nonblank recovery reason.
Other decisions reject recovery child IDs.
Each result stores criterion ID, description, verification method, hint, and nullable pass state.
Successful reviews store true or false.
Failed or abandoned reviews store null.
Hydration rejects blank criterion descriptions and undefined verification methods through the shared criterion content rule.

Each criterion snapshot contains its ID, description, verification method, hint, and optional pass result.
Successful execution reviews require one result for every current criterion.
Failed or abandoned execution reviews preserve criterion snapshots without pass results.

# Operations

`ReviewSuccessfulExecution` requires a succeeded execution and the matching pending item attempt.
It also requires an authoritative `WorkItemHierarchySnapshot` immediately before the mutation context.
All criteria passing permits `Approved` only when the hierarchy completion check passes.
Open children prevent parent approval without changing the item or consuming its pending review.
Done children require closed descendant branches.
Cancelled children close their branches.
See [work item decomposition](work-item-decomposition.md) for the complete hierarchy contract.
Any failed criterion produces `Rejected` and moves the item to `Rejected`.

`ReviewFailedExecution` requires a failed or abandoned execution, a cause, a recommendation, and a recovery decision.
`Retry` moves the item to `Ready`.
`Unresolved` moves it to `Blocked` and requires a reason.
`Cancel` moves it to `Cancelled` and requires a reason.
`Decompose` requires the separate `ReviewFailedExecutionAndDecompose` operation and otherwise returns a validation error.
Failed and abandoned executions cannot move an item to `Done`.

`ReviewFailedExecutionAndDecompose` accepts cause, recommendation, reason, an explicit clear-resolution flag, child specifications, hierarchy, and context.
It requires a clear resolution, nonblank failure details, and at least one new direct child.
It prevalidates every aggregate and the combined final graph before changing the parent.
The final parent becomes `Ready` and adds every recovery child ID after its existing prerequisites.
Every recovery child starts in `Backlog` with `ParentId` equal to the reviewed item.
The immutable review and review event snapshot the exact ordered child IDs.
The completed execution remains unchanged.
These explicit prerequisites prevent retries until all recovery children are `Done`.
Cancelled recovery children do not satisfy prerequisites.
See [failure recovery documentation](../../docs/work-recovery.md) for the complete API and transaction boundary.

Legacy review operations require an active reviewer whose ID matches the mutation context.
Caller review operations require caller attribution but do not load an actor or check reviewer identity.
New caller reviews preserve any legacy executor ID, leave reviewer ID null, and leave `IsSelfReview` null.
They do not infer self-review or independence from attribution kind, label, or equal values.
Both operation paths require the matching current execution ID, item, and attempt in `AwaitingReview`.
The operation clears that reference after it validates both the review and item states.
It returns no aggregates or events and changes neither state on failure.
Storage must enforce one review per execution and protect item updates with compare-and-swap.
Application review handlers use caller-attributed domain operations without actor or profile stores.
They load the current item and execution, plus authoritative hierarchy data where required.
They preserve successful-review criteria, current-attempt validation, one-review uniqueness, and transactional writes.
Persistence stores caller review claims without reviewer actor IDs or actor lookups.
Review history preserves legacy executor and reviewer IDs when they exist.
It returns unknown legacy attribution when old snapshots lack reviewer role data.
It preserves legacy self-review values and returns null for new caller reviews.
Schema version 9 removes review actor foreign keys and keeps item and execution references.
HTTP success, failure, and decomposition routes require root caller attribution.
They use the shared audited-request parser and server time.
They do not load reviewer actors, compare caller claims, or infer self-review.
Review attribution remains separate from execution start and completion attribution.

All item content edits fail during execution and pending review.
The review stores copied criterion snapshots so later item edits cannot change its basis.

# Events

Review operations return `WorkReviewRecorded` and `WorkItemReviewRecorded`.
Each event records aggregate identity, available legacy actor IDs, caller attribution, version, and occurrence time.
The review event stores copied criterion snapshots, review links, nullable historical self-review claim, verdict, and recovery details.
Coordinated recovery then returns `WorkItemDecomposed`, ordered child creation events, and `WorkItemDependenciesChanged`.
All parent events use the final parent version, with one increase per loaded parent.
Every event uses the same mutation context and time.

See [work execution](work-execution.md) and [work item lifecycle](work-item-status-lifecycle.md).
