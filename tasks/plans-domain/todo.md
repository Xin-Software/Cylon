# Tasks: Plans Domain

See [plan.md](./plan.md) for the approved design and implementation decisions.
Keep tasks ordered by their explicit dependencies.
Record exact verification results after each slice.

## Task 1: Establishing plan creation

Dependencies: None.

Likely files: plan aggregate, typed identities, status, creation events, and creation tests.
Keep this slice focused on creation and rehydration.

- [x] Create valid draft plans with typed identities and deterministic timestamps.
- [x] Validate state, agreement consistency, identity, revisions, and checklist integrity during rehydration.
- [x] Emit a complete creation snapshot using `WorkDomainEvent`.

Verification: `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj --filter FullyQualifiedName~PlanCreationTests` passed, 7 passed.

## Task 2: Editing plan content

Dependencies: Task 1.

Likely files: plan state, content mutations, content events, and content tests.

- [x] Implement title and markdown body edits with expected-revision checks.
- [x] Increase content revision on changes; preserve no-op state and events.
- [x] Preserve event snapshots, deterministic timestamps, failure atomicity, and existing aggregate version conventions.

Verification: `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj --filter FullyQualifiedName~PlanMutationTests` passed, 6 passed.

## Checkpoint: Content foundation

- [x] Focused creation and content tests pass.
- [x] The domain project builds without new warnings.

## Task 3: Editing the ordered checklist

Dependencies: Task 2.

Likely files: checklist entry, checklist mutations, checklist events, and checklist tests.

- [x] Support adding, editing, removing, reordering, checking, and unchecking entries.
- [x] Permit human and agent contexts; reject missing, duplicate, or malformed entry IDs.
- [x] Enforce revision checks, immutable snapshots, no-op behavior, and atomic validation.

Verification: `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj --filter FullyQualifiedName~PlanChecklistTests` passed, 5 passed.

## Task 4: Controlling the plan lifecycle

Dependencies: Tasks 2 and 3.

Likely files: lifecycle mutations, lifecycle events, plan validation, and lifecycle tests.

- [x] Support human agreement, reagreement, and withdrawal with matching active actor identity.
- [x] Preserve agreement during content edits; clear agreement fields on withdrawal and retain audited history.
- [x] Support closure with unchecked entries and abandonment; reject every mutation after terminal status.

Verification: `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj --filter FullyQualifiedName~PlanLifecycleTests` passed, 5 passed.

## Checkpoint: Plan aggregate

- [x] All plan tests pass.
- [x] Audit events contain identity, actor, time, aggregate version, and relevant old and new values.
- [x] Content revision remains distinct from aggregate version and lifecycle changes.

Verification: `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj --filter FullyQualifiedName~Cylon.Tests.Domain.Plans` passed, 23 passed.

## Task 5: Linking work items to plans

Dependencies: Task 1.

Likely files: work item aggregate, creation mutations, creation events, snapshots, and identity tests.

- [x] Add immutable optional `PlanId` and validate supplied IDs without loading plans.
- [x] Preserve identity through rehydration and creation event snapshots.
- [x] Keep existing null-plan callers source-compatible and behavior-compatible.

Verification: `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj --filter FullyQualifiedName~WorkItemPlanTests` passed, 10 passed.

## Task 6a: Enforcing dependency boundaries

Dependencies: Task 5.

Likely files: dependency graph, hierarchy graph, creation and dependency mutation entry points, and graph tests.

- [x] Require equal plan IDs on every validated dependency edge, including transitive edges.
- [x] Accept cross-tree same-plan edges and existing null-plan edges.
- [x] Preserve cycle, missing-target, and completion-deadlock checks without partial mutations.

Verification: `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj --filter FullyQualifiedName~WorkItemPlanTests` passed, 10 passed.

## Task 6b: Preserving plan identity during decomposition

Dependencies: Task 6a.

Likely files: decomposition operations, child specifications, hierarchy validation, and decomposition tests.

- [x] Copy parent plan identity to every descendant created by decomposition.
- [x] Reject supplied hierarchy mismatches before any aggregate mutation.
- [x] Preserve valid same-plan dependencies and existing null-plan decomposition.

Verification: Focused decomposition and hierarchy tests passed within the 244-test graph, hierarchy, execution, and recovery run.

## Task 6c: Checking execution and recovery paths

Dependencies: Task 6b.

Likely files: execution validation, recovery operations, execution tests, and recovery tests.

- [x] Reject cross-plan dependency snapshots during execution and recovery.
- [x] Inherit plan identity during automatic recovery decomposition.
- [x] Preserve atomic failure behavior and all existing execution and review lifecycle rules.

Verification: Focused graph, hierarchy, execution, and recovery tests passed, 244 passed. The full domain suite passed, 539 passed.

## Task 7: Documenting and reviewing the result

Dependencies: Tasks 4, 6a, 6b, and 6c.

Likely files: human plan documentation, domain knowledge, domain index, dependency documentation, and decomposition documentation.
Update further directly affected concepts only when their existing claims become incorrect.

- [x] Document plan rules, revised dependency boundaries, inherited identity, and persistence limitations.
- [x] Record focused tests, complete solution tests, build results, and remaining limitations.
- [x] Obtain independent PASS review of the merged feature diff in an isolated worktree.

Verification:

- [x] `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj`: passed, 539 tests.
- [x] `dotnet test Cylon.slnx`: passed, 707 tests (539 domain, 148 application, 20 API).
- [x] `dotnet build Cylon.slnx`: succeeded with 0 warnings and 0 errors.
- [x] Independent review reports PASS against the approved plan and current `main`.

The feature branch merged `main` at `5922bff` without conflicts.
The merge preserved all EF Core migration changes.
The prior review covered the pre-merge diff and does not satisfy this review.
The merged feature diff passed independent review at `c33e887` in a separate, read-only worktree.
The final fresh review includes this result-recording documentation change.
Durable plan storage and linked work-item persistence remain outside this domain-only change.

## Final Checkpoint

- [x] All acceptance criteria pass without disabled tests or weaker validation.
- [x] The coordinator integrates only reviewed changes.
- [x] Existing plans and unrelated working-tree changes remain unchanged.
- [x] Clean temporary worktrees are removed after integration.

The coordinator fast-forwarded `main` to independently reviewed commit `d098e0e`.
Post-integration solution tests passed: 707 tests, with no failures or skipped tests.
The solution build completed with zero warnings and errors.
The coordinator removed the clean implementation worktree and preserved unrelated repository instruction changes.
