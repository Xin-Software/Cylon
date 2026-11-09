# Implementation Plan: Cylon Work Tracking Domain

## Overview

Cylon tracks work items. A work item can be decomposed into child work items.
Actors (humans or agents) attempt a work item. Each attempt is a recorded work execution.
An actor then records a formal review of every completed execution, including failed and abandoned attempts.
The reviewer can be the executor.
Dependencies are separate from decomposition. They can connect items in different branches or different trees.
Every change must be auditable: who did it, when, and what changed.

## Current State (review on 2026-11-08)

Baseline: `dotnet test Cylon.slnx` builds and passes 143 tests.

### What works

- `WorkItem` validates its state with FluentValidation.
- `WorkItem` enforces a status transition table.
- `WorkItem` has an optimistic version that increases once per loaded instance.
- Mutations return `Result<(WorkItem, Event[])>` and leave state unchanged on failure.
- Tests cover the mutations and the transition table well.

### Gaps

| # | Area | Finding | Location |
|---|------|---------|----------|
| 1 | Audit | Events contain only the ID. They have no actor, no version, and no old or new values. | `src/Cylon.Domain/WorkItems/WorkItemEvents.cs` |
| 2 | Audit | Mutations never set `UpdatedAt`. | `src/Cylon.Domain/WorkItems/WorkItemMutations.cs` |
| 3 | Audit | Mutations use `DateTimeOffset.UtcNow` and `Event.OccurredAtUtc` separately. The two timestamps can differ. | `WorkItemMutations.cs`, `libs/Xin.Libs.Framework/Event.cs` |
| 4 | Audit | A mutation with an unchanged value still increases the version and emits an event. | `WorkItemMutations.cs` |
| 5 | Lifecycle | `SetStatus` allows `AwaitingReview -> Done` without a review record. | `WorkItemMutations.cs` |
| 6 | Lifecycle | No transition goes to or from `InReview`. | `WorkItem.cs` |
| 7 | Lifecycle | Title, description, kind, and criteria can change after `Done` or `Cancelled`. | `WorkItemMutations.cs` |
| 8 | Decomposition | `ParentId` is set at creation only. No rules exist for parent status or child completion. | `WorkItem.cs` |
| 9 | Dependencies | No check for self-dependency, duplicates, or cycles. | `WorkItem.cs` |
| 10 | Review | `VerificationCriteria` has no identity. A review cannot give a verdict for each criterion. File name `AcceptanceCriteria.cs` does not match the type. | `src/Cylon.Domain/WorkItems/AcceptanceCriteria.cs` |
| 11 | Execution | `WorkExecution` is empty. | `src/Cylon.Domain/WorkExecutions/WorkExecution.cs` |
| 12 | Actors | `AgentWorkActor` has no factory or constructor. `Id` is never set. `AgentProfile.Id` is never set. No human actor exists. | `src/Cylon.Domain/WorkActors/` |
| 13 | Review | No review concept exists. | — |

## Architecture Decisions

These decisions are recorded answers from the user. They are not open for discussion in this plan.

- **Audit strategy (`rich-events-log`):** Aggregates stay state-based. Each mutation emits rich domain events.
  SQLite stores aggregate state and audit entries durably in the same database transaction.
  An audit event handler writes every event to an append-only audit log in the same transaction.
  The framework already supports this: `UnitOfWorkMiddleware` (Order 0) wraps `DispatchEventsMiddleware` (Order 100).
  A handler that implements `IEventHandler<Event>` receives every event, because `ResolveHandlers` walks the base types to `Event`.
  If the audit write fails, the handler returns a failure and the transaction rolls back.
- **Event content:** Each event records the aggregate ID, the actor ID, the timestamp, and the new aggregate version.
  Change events also record the old value and the new value.
- **Mutation context:** Each mutation receives a `MutationContext(WorkActorId ActorId, DateTimeOffset Now)`.
  This removes hidden calls to `UtcNow` and makes tests deterministic.
- **Aggregates (`separate`):** `WorkItem`, `WorkExecution`, and `WorkReview` are separate aggregates.
  `WorkExecution` and `WorkReview` reference `WorkItem` by ID.
- **Status control (`intent-methods`):** Intent operations replace `SetStatus`.
  Executions and reviews drive the `InProgress`, `AwaitingReview`, `Rejected`, and `Done` statuses.
- **Cross-aggregate operations:** Pure static functions take all affected aggregates and return all events.
  The application layer loads and saves the aggregates in one unit of work.
- **Decomposition (`any`):** Any work item can have executions, also a parent item.
  A parent item still needs its own review.
  A parent cannot become `Done` while a child remains open.
- **Dependencies:** `ParentId` records containment. `Dependencies` records prerequisite work item IDs.
  A dependency can reference an item in another branch or another tree.
  Containment does not automatically create dependency links.
  Every declared dependency must be `Done` before execution starts.
  Missing dependencies, self-dependencies, duplicate dependencies, and dependency cycles are rejected.
- **Self-review (`selfReview=true`):** The executor can review their own execution.
  The review event records `IsSelfReview` so that the audit trail shows it.
- **Actors (`humanActors=true`):** One `WorkActor` aggregate represents humans and agents through a `Kind` field.
  Each agent execution records the provider and model actually used.
  The execution and its audit event preserve these values independently of later actor or profile changes.
- **Unchanged values:** An unchanged value creates no event and changes neither the version nor `UpdatedAt`.
- **Review status:** Remove `InReview`. Every completed execution moves the item to `AwaitingReview`.
- **Successful execution review:** Approval requires every verification criterion to pass.
  Approval sets the item to `Done`. Rejection sets it to `Rejected`.
- **Failure review:** Failed and abandoned executions also require a formal review.
  The review identifies the cause and whether another work item is necessary.
  Recovery depends on the situation. A clear resolution can automatically decompose the failed item into child items.
  A failure review cannot mark the item `Done`.
  Confirmed recovery actions are `Retry`, `Decompose`, `Unresolved`, and `Cancel`.
  They lead to `Ready`, `Ready` with recovery prerequisites, `Blocked`, and `Cancelled`, respectively.
  Unresolved and cancellation decisions require a reason.
  Cancelled children are closed and permit parent approval.
- **Immutability:** A completed execution is immutable. A recorded review is immutable.
  A `Done` or `Cancelled` work item is immutable.

### Lifecycle proposal

The completed-execution review rule is confirmed.
The user confirmed the recovery states below. A failure review selects an explicit recovery decision.

```
Backlog --MarkReady--> Ready --StartExecution--> InProgress
InProgress --CompleteExecution(Succeeded|Failed|Abandoned)--> AwaitingReview
InProgress --Block(reason)--> Blocked --Unblock--> Ready
AwaitingReview --RecordSuccessfulExecutionReview(Approved)--> Done
AwaitingReview --RecordSuccessfulExecutionReview(Rejected)--> Rejected --StartExecution--> InProgress
AwaitingReview --RecordFailureReview(Retry)--> Ready
AwaitingReview --RecordFailureReview(Decompose, child specifications)--> Ready
AwaitingReview --RecordFailureReview(Unresolved, reason)--> Blocked
Any non-terminal --Cancel(reason)--> Cancelled
```

Failure reviews record the selected recovery action and any related work item IDs.
Automatic decomposition commits the review, children, parent changes, and audit events in one transaction.
When recovery children are prerequisites, the same operation explicitly adds their dependency links.
Those dependencies prevent the parent from restarting before the recovery work is `Done`.

## Task List

Tasks are tracked in [todo.md](./todo.md).

### Phase 1: Audit-ready foundation
- [x] Task 1: Add mutation context and rich work item events
- [x] Task 2: Persist aggregate state and append-only audit events in one SQLite transaction
- [x] Task 3: Give verification criteria an identity and validate dependencies
- [x] Task 4: Model human and agent work actors
- [x] Task 5: Validate dependency graphs across branches and trees

### Checkpoint: Foundation

### Phase 2: Lifecycle
- [x] Task 6: Replace `SetStatus` with intent operations
- [x] Task 7: Add the `WorkExecution` aggregate
  SQLite execution and actor persistence integration passed all 45 application tests.
- [x] Task 8: Review successful, failed, and abandoned executions
  SQLite review and decomposition integration passed all 72 application tests.

### Checkpoint: Full lifecycle

### Phase 3: Decomposition
- [x] Task 9: Decompose work items
  Domain decomposition and criterion validation passed all 382 domain tests.
  Durable application integration passed all 72 application tests. Independent hierarchy review remains pending.
- [x] Task 10: Apply automatic decomposition after a failure review

### Checkpoint: Domain complete

The final solution passed all 533 tests: 420 domain tests and 113 application tests.
The build completed with zero warnings and errors.
Independent reviews approved the lifecycle, hierarchy, SQLite schema fixes, and atomic recovery flow.
Human review of the completed domain remains pending.

### Later (not in this plan)
- A query that shows the audit trail for a work item, its children, its executions, and its reviews.
- SQLite persistence is required in Task 2, not deferred to a later phase.

## Risks and Mitigations

| Risk | Impact | Mitigation |
|------|--------|------------|
| Rich events change many existing tests. | Medium | Do Task 1 first. Update the test helpers once. |
| An event is not in the event sink, so the audit log misses it. | High | The application handler adds all mutation events to `IEventSink`. A Task 2 test fails if a command commits without audit entries. |
| A failed audit write leaves a committed change without a record. | High | The audit handler runs inside the unit of work. A failure rolls back the change. Task 2 tests this. |
| Cross-aggregate rules (dependencies, parent completion) need data from other aggregates. | High | Use pure functions that receive the other aggregates as arguments. Test them without infrastructure. |
| Concurrent executions on the same item. | High | Store `CurrentExecutionId` on `WorkItem`. Rely on the optimistic version at save time. |
| A profile change obscures the model used for an earlier attempt. | High | Snapshot provider and model on each execution and its audit event. |
| Dependency checks miss another branch or a concurrent graph change. | High | Load the complete reachable graph. Protect graph validation and writes within the transaction. |
| Automatic recovery creates children but loses the review or audit events. | High | Commit all affected aggregates and audit entries atomically. Test rollback on failure. |
| Event schema changes after audit data exists. | Medium | Store the event type name and a schema version in each audit entry. Never rewrite old entries. |

## Open Questions

The six original questions are answered in Architecture Decisions.

The user confirmed recovery actions and cancelled-child behavior before Task 8.

Task 9 defines workflow deadlock checks involving containment and dependency links.
A parent depending on a child is valid. A child depending on its parent fails the combined completion check.
No unresolved recovery decisions remain.
