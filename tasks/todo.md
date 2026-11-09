# Task List: Cylon Work Tracking Domain

See [plan.md](./plan.md) for the decisions and the open questions.

Common verification for every task:
- Tests pass: `dotnet test Cylon.slnx`
- Build has no new warnings.

---

## Phase 1: Audit-ready foundation

### Task 1: Add mutation context and rich work item events

**Description:** Each work item mutation receives a `MutationContext` with the actor ID and the time.
Each mutation emits a specific event with the actor, the time, the new version, and the old and new values.
Mutations set `UpdatedAt`. `Create` emits a full snapshot event.

**Acceptance criteria:**
- [x] Specific creation and change events replace `WorkItemUpdatedEvent`.
  Each event has `ActorId`, `Version`, and inherited `OccurredAtUtc` equal to `context.Now`.
- [x] Each state-changing mutation sets `UpdatedAt` to `context.Now`. No domain code calls `DateTimeOffset.UtcNow`.
- [x] An unchanged value emits no event and changes neither the version nor `UpdatedAt`.

**Verification result:** The domain test project passed all 148 tests after Task 1.

**Dependencies:** None

**Files likely touched:**
- `src/Cylon.Domain/MutationContext.cs` (new)
- `src/Cylon.Domain/WorkItems/WorkItemEvents.cs`
- `src/Cylon.Domain/WorkItems/WorkItemMutations.cs`
- `tests/Cylon.Tests.Domain/WorkItems/WorkItemMutationTests.cs`

**Estimated scope:** Medium

### Task 2: Persist aggregate state and append-only audit events in one SQLite transaction

**Description:** This task implements the recorded `rich-events-log` decision.
An `AuditEventHandler` implements `IEventHandler<Event>`, so it receives every event.
The handler converts each event to an `AuditEntry` and appends it to an `IAuditLog`.
`DispatchEventsMiddleware` runs inside `UnitOfWorkMiddleware`, so the write is part of the same transaction.
SQLite is the required persistence implementation. No in-memory store remains as an application fallback.

**Acceptance criteria:**
- [x] `AuditEntry` contains the entry ID, the aggregate type and ID, the aggregate version, the actor ID, the time, the event type name, a schema version, and the serialized event.
- [x] `IAuditLog` has only an append operation and read operations. No operation updates or deletes an entry.
- [x] An application test runs a `WorkItem` command through the command bus. The test asserts one audit entry for each emitted event.
- [x] SQLite commits aggregate writes and audit appends in the same transaction.
  Audit failures, later handler failures, exceptions, and cancellation roll back both.
- [x] File-backed integration tests prove aggregate state and audit entries survive reopening the database.
- [x] Separate connection tests verify stale saves cannot overwrite newer state.

**Verification result:** SQLite passed all 26 application tests after the cancellation regression fix.
All 223 domain tests and the solution build passed before that infrastructure-only fix.
The independent reviewer approved the SQLite implementation after verifying the cancellation fix.

**Dependencies:** Task 1

**Files likely touched:**
- `src/Cylon.Application/Auditing/AuditEntry.cs` (new)
- `src/Cylon.Application/Auditing/IAuditLog.cs` (new)
- `src/Cylon.Application/Auditing/AuditEventHandler.cs` (new)
- `src/Cylon.Infrastructure/Auditing/SqliteAuditLog.cs` (new)
- `src/Cylon.Infrastructure/Persistence/` (SQLite store, schema, and unit of work)
- `tests/Cylon.Tests.Application/Auditing/AuditEventHandlerTests.cs` (new test project)

**Estimated scope:** Medium

### Task 3: Give verification criteria an identity and validate dependencies

**Description:** Each verification criterion gets a `VerificationCriterionId`.
A review can then refer to each criterion. The work item rejects invalid dependencies.
Dependencies remain separate from `ParentId` and can reference other branches or trees.

**Acceptance criteria:**
- [x] `VerificationCriterion` has an `Id`. IDs are unique in one work item. The file name matches the type name.
- [x] A work item cannot depend on itself. The dependency list has no duplicates.
- [x] Creation and dependency changes preserve valid cross-branch and cross-tree references without changing `ParentId`.
- [x] A `Done` or `Cancelled` work item rejects all edits.

**Verification result:** Tasks 3 and 5 passed 176 work item tests and all 223 domain tests after snapshot regression fixes.

**Dependencies:** Task 1

**Files likely touched:**
- `src/Cylon.Domain/WorkItems/VerificationCriterion.cs` (renamed from `AcceptanceCriteria.cs`)
- `src/Cylon.Domain/WorkItems/WorkItem.cs`
- `src/Cylon.Domain/WorkItems/WorkItemMutations.cs`
- `tests/Cylon.Tests.Domain/WorkItems/WorkItemMutationTests.cs`

**Estimated scope:** Medium

### Task 4: Model human and agent work actors

**Description:** Create work actors with factories and audit events.
The model includes human actors (recorded decision `humanActors=true`).
One `WorkActor` aggregate uses `Kind` to distinguish humans from agents.
Each agent execution will preserve its provider and model in Task 7.

**Acceptance criteria:**
- [x] A factory creates `WorkActor` instances with valid IDs and a human or agent `Kind`. It emits a created event.
- [x] An agent actor references an `AgentProfileId`. `AgentProfile` has a factory that sets its `Id`.
- [x] An actor can be deactivated.
- [x] Tasks 7 and 8 enforce that a deactivated actor cannot start an execution or record a review.

**Verification result:** The actor and profile tests passed all 47 tests. All 219 domain tests passed.

**Dependencies:** Task 1

**Files likely touched:**
- `src/Cylon.Domain/WorkActors/WorkActor.cs`
- `src/Cylon.Domain/WorkActors/AgentWorkActor.cs`
- `src/Cylon.Domain/WorkActors/AgentProfile.cs`
- `tests/Cylon.Tests.Domain/WorkActors/WorkActorTests.cs` (new)

**Estimated scope:** Medium

### Task 5: Validate dependency graphs across branches and trees

**Description:** Validate prerequisite links independently of containment.
The application supplies the complete reachable dependency graph, including other branches and trees.

**Acceptance criteria:**
- [x] Creation and `SetDependencies` reject missing targets and direct or transitive dependency cycles.
- [x] Tests accept valid cross-tree references and diamond graphs. Cycle errors identify the involved work item IDs.
- [x] Failed validation leaves state and events unchanged. Document transaction protection against concurrent graph changes.

**Verification:**
- [x] Run the dependency graph and work item mutation tests.
- [x] Check that validation does not restrict graph traversal to the item's decomposition tree.

**Dependencies:** Task 3

**Files likely touched:**
- `src/Cylon.Domain/WorkItems/DependencyGraph.cs` (new)
- `src/Cylon.Domain/WorkItems/WorkItemMutations.cs`
- `tests/Cylon.Tests.Domain/WorkItems/DependencyGraphTests.cs` (new)

**Estimated scope:** Medium

### Checkpoint: Foundation
- [x] Resolve review findings: stale saves, rehydrated write bypasses, and mutable event snapshot properties.
  The independent reviewer approved all three fixes and found no required changes.
- [x] All tests pass after the SQLite replacement: 223 domain tests and 26 application tests.
- [x] Every work item event identifies the actor, the time, and the change.
- [x] The implemented create command writes its events to the audit log. A failed audit write rolls back the command.
  Direct infrastructure store writes remain trusted and do not enforce audit entry creation.
- [x] Human review of the event shape and the audit entry shape before Phase 2.
  The user approved proceeding after the SQLite replacement passed independent review.
- [x] Valid cross-tree dependencies pass. Missing targets and dependency cycles fail.

---

## Phase 2: Lifecycle

### Task 6: Replace `SetStatus` with intent operations

**Description:** Remove the public `SetStatus`. Add `MarkReady`, `Block(reason)`, `Unblock`, and `Cancel(reason)`.
Each operation emits a specific event. The reason is part of the event.

**Acceptance criteria:**
- [x] `SetStatus` is not public. Each intent operation allows only the transitions in the plan lifecycle.
- [x] `Block` and `Cancel` require a non-empty reason. The event records the reason.
- [x] Remove `InReview`. No public operation bypasses the required execution review.

**Verification result:** All 247 domain tests and seven focused SQLite creation tests passed.
The full application compatibility check runs alongside Task 7.

**Dependencies:** Task 1

**Files likely touched:**
- `src/Cylon.Domain/WorkItems/WorkItem.cs`
- `src/Cylon.Domain/WorkItems/WorkItemMutations.cs`
- `src/Cylon.Domain/WorkItems/WorkItemEvents.cs`
- `tests/Cylon.Tests.Domain/WorkItems/WorkItemLifecycleTests.cs` (new)

**Estimated scope:** Medium

### Task 7: Add the `WorkExecution` aggregate

**Description:** A `WorkExecution` records one attempt of a work item by one actor.
`StartExecution` and `CompleteExecution` change the execution and the work item together.

**Domain verification result:** All 311 domain tests passed. All 28 application compatibility tests passed.
SQLite execution and trusted actor persistence passed all 45 application tests.
Schema version 2 preserves existing work item and audit rows during migration.

**Acceptance criteria:**
- [x] `StartExecution` requires `Ready` or `Rejected`, an active executor, and no current execution.
  Every declared dependency must exist and be `Done`, including dependencies in other trees.
  The operation records `InProgress`, `CurrentExecutionId`, and the attempt number.
- [x] Agent executions require non-empty provider and model values for the actual attempt.
  The execution and its started event retain these snapshots after actor or profile changes.
  Human executions do not require agent metadata.
- [x] `CompleteExecution` accepts `Succeeded`, `Failed`, or `Abandoned`. Only the executor can complete it.
  Every outcome sets the item to `AwaitingReview`. A new execution cannot start before review.
- [x] A completed execution rejects all changes. Both aggregates emit events.

**Dependencies:** Tasks 3, 4, 5, 6

**Files likely touched:**
- `src/Cylon.Domain/WorkExecutions/WorkExecution.cs`
- `src/Cylon.Domain/WorkExecutions/WorkExecutionEvents.cs` (new)
- `src/Cylon.Domain/WorkExecutions/WorkExecutionOperations.cs` (new)
- `tests/Cylon.Tests.Domain/WorkExecutions/WorkExecutionTests.cs` (new)

**Estimated scope:** Medium

### Task 8: Review successful, failed, and abandoned executions

**Description:** A `WorkReview` is an immutable record of a review of any completed execution.
`RecordReview` creates the review and changes the work item status.
The executor can review their own execution (recorded decision `selfReview=true`).

**Domain verification result:** All 26 focused review tests and all 337 domain tests passed.
SQLite review and authoritative hierarchy integration passed the final 113 application tests.

**Acceptance criteria:**
- [x] `RecordReview` requires `AwaitingReview`, the corresponding completed execution, and an active reviewer.
  The execution must belong to this item and its pending review.
  The reviewer can be the executor. Tests cover all three execution outcomes.
- [x] The `WorkReviewRecorded` event records `IsSelfReview`. A test covers a self-review and a review by another actor.
- [x] A successful execution review contains exactly one result for each verification criterion.
  `Approved` requires every criterion to pass and sets the item to `Done`.
  `Rejected` sets the item to `Rejected`.
- [x] A failed or abandoned execution review records the cause, recovery decision, and need for another work item.
  It cannot mark the item `Done` or fabricate passing criteria.
  The user confirmed `Retry`, `Decompose`, `Unresolved`, and `Cancel` recovery states.
  Decomposition cannot complete until Task 10 creates the recovery children and prerequisite links atomically.
- [x] The review has no mutation methods. Invalid or duplicate reviews leave all aggregates and events unchanged.
  Task 10 implements the atomic decomposition recovery path.

**Dependencies:** Task 7

**Files likely touched:**
- `src/Cylon.Domain/WorkReviews/WorkReview.cs` (new)
- `src/Cylon.Domain/WorkReviews/WorkReviewEvents.cs` (new)
- `src/Cylon.Domain/WorkReviews/WorkReviewOperations.cs` (new)
- `tests/Cylon.Tests.Domain/WorkReviews/WorkReviewTests.cs` (new)

**Estimated scope:** Medium

### Checkpoint: Full lifecycle
- [x] All tests pass.
- [x] One test runs Backlog → Ready → InProgress → AwaitingReview → Rejected → InProgress → AwaitingReview → Done.
- [x] The test asserts the complete, ordered audit trail with actors and versions.
- [x] Failed and abandoned executions cannot restart without a review.
- [x] Historical agent executions retain their recorded provider and model.
- [ ] Human review before Phase 3.
  Phase 3 implementation proceeded during the approved implementation run without this separate human checkpoint.

---

## Phase 3: Decomposition

### Task 9: Decompose work items

**Description:** `Decompose(parent, children, context)` creates child items under a parent.
A parent cannot become `Done` while a child remains open.

**Acceptance criteria:**
- [x] A `Done` or `Cancelled` parent cannot get new children. The parent emits a `WorkItemDecomposed` event with the child IDs.
- [x] Each child emits a created event with the `ParentId`.
- [x] `RecordReview` with `Approved` fails for a parent with an open child.
- [x] Decomposition preserves existing dependency links and does not implicitly equate containment with prerequisites.
- [x] Check for workflow deadlocks that combine parent completion rules with dependency links.
  Do not reject a valid parent-to-child prerequisite merely because it overlaps containment.

**Dependencies:** Tasks 5, 8

**Files likely touched:**
- `src/Cylon.Domain/WorkItems/WorkItemDecomposition.cs` (new)
- `src/Cylon.Domain/WorkItems/WorkItemEvents.cs`
- `src/Cylon.Domain/WorkReviews/WorkReviewOperations.cs`
- `tests/Cylon.Tests.Domain/WorkItems/WorkItemDecompositionTests.cs` (new)

**Estimated scope:** Medium

### Task 10: Apply automatic decomposition after a failure review

**Description:** A failure review can automatically create recovery children when it records a clear resolution.
The operation receives the discovered cause and child specifications.
It creates the review and decomposition together, rather than leaving an unactioned recommendation.

**Acceptance criteria:**
- [x] The operation records the review, creates children, and updates the parent atomically.
  The review records the cause and links to the new child items.
- [x] When recovery children are prerequisites, the operation explicitly adds their dependency links using Task 5 validation.
  Tests prove that unfinished recovery dependencies prevent another parent execution.
- [x] Tests cover failed and abandoned execution recovery.
  Any failure leaves no partial children, review records, parent changes, or audit entries.

**Verification:**
- [x] Run the failure recovery domain tests and application transaction tests.
- [x] Verify the ordered audit trail includes the failure, review, decomposition, and prerequisite changes.

**Dependencies:** Tasks 2, 8, 9

**Files likely touched:**
- `src/Cylon.Domain/WorkReviews/WorkReviewOperations.cs`
- `src/Cylon.Application/WorkReviews/RecordFailureReviewHandler.cs` (new)
- `tests/Cylon.Tests.Domain/WorkReviews/WorkRecoveryTests.cs` (new)
- `tests/Cylon.Tests.Application/WorkReviews/WorkRecoveryTransactionTests.cs` (new)

**Estimated scope:** Medium

### Checkpoint: Domain complete
- [x] All tests pass: 533 total, including 420 domain and 113 application tests.
- [x] All gaps in the plan review are closed or recorded as decisions.
  Independent reviewers approved the final hierarchy/schema fixes and atomic recovery implementation.
  Authentication and an audit-trail query remain outside this domain implementation.
- [ ] Human review of the complete domain and its audit trail.
