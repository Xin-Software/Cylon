# Implementation Plan: Plans Domain

## Overview

Implement a separate `Plan` aggregate for agreed direction and an ordered checklist.
Add optional plan identity to work items and enforce closed plan boundaries.
Keep application commands, API endpoints, persistence, and knowledge-document relationships outside this change.

The user approved separate planning files and delegated implementation on 2026-11-09.
Tasks appear in [todo.md](./todo.md).

## Agreed Design

- A plan contains `PlanId`, title, markdown body, ordered checklist, status, revision, and timestamps.
- Each checklist entry contains an ID, text, and checked state.
- Status values are `Draft = 10`, `Agreed = 20`, `Closed = 80`, and `Abandoned = 99`.
- Humans and agents can create plans, edit content, and change checklist entries.
- Only a human can agree to a plan or withdraw agreement.
- Agreement records `AgreedRevision`, `AgreedBy`, and `AgreedAt`.
- Content edits increase `Revision`; they do not reset `Agreed` status.
- `Revision > AgreedRevision` identifies content changes since agreement.
- Reagreement records the current content revision.
- Withdrawal returns the plan to `Draft` and clears current agreement fields.
- Audit events preserve earlier agreements and withdrawals.
- Closing does not require checked entries or completed work items.
- Closed and abandoned plans reject all mutations.
- Plan changes never create, read, validate, or change work items.
- Work items can reference a plan before agreement.
- `WorkItem.PlanId` is optional, immutable, and set at creation or rehydration.
- Children inherit the parent plan, including automatic recovery decomposition.
- Dependencies require equal plan IDs; two missing plan IDs also match.
- Different roots within one plan can depend on each other.
- Planned and unplanned items cannot depend on each other.
- Domain operations do not check plan existence or status.
- Plans contain no explicit knowledge-document relationships.

## Implementation Decisions

Use the existing state-based aggregate, typed ID, `Result`, `MutationContext`, and rich event patterns.
Do not introduce a conversion operation, synchronization service, or plan repository.

Keep aggregate `Version` separate from content `Revision`.
Use existing optimistic aggregate version conventions for state changes.
Increase content revision for title, body, and checklist changes only.
Every mutation receives the expected content revision and rejects a mismatch before changing state.
Document that persistence must also enforce aggregate versions for concurrent lifecycle changes.

Use supplied `WorkActor` snapshots for human-only operations.
Validate actor identity against `MutationContext.ActorId` and require an active human, following existing actor-sensitive operations.
Other mutations use `MutationContext`, without adding a separate authorization system.

Creation starts with `Draft`, version one, content revision one, and no agreement.
Allow closure or abandonment from either nonterminal status.
Repeated agreement without content changes creates no event.
Unchanged content creates no event and changes neither timestamps nor revisions.
Terminal guards run before no-op handling.
Reject blank titles and checklist text; permit an empty markdown body.
Validate timestamps, IDs, revisions, agreement consistency, and collection integrity during rehydration.

Keep existing callers compatible through optional trailing plan IDs or equivalent existing patterns.
Do not silently remove plan identity from domain creation events or snapshots.
Do not change storage schemas in this domain-only implementation.
Document that durable plan storage and linked work-item persistence require a later implementation.

## Implementation Sequence

1. Establish plan identity, state, creation, and validation.
2. Implement audited content editing.
3. Implement ordered checklist operations.
4. Implement agreement, withdrawal, and terminal lifecycle operations.
5. Add work item plan identity and audit snapshots.
6. Enforce plan boundaries across graph, hierarchy, decomposition, execution, and recovery validation.
7. Update documentation and verify the complete change.

Each task includes focused tests and explicit prerequisites in [todo.md](./todo.md).

## Verification

- Run focused tests after each slice using the existing xUnit and VSTest setup.
- Run `dotnet test tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj` after domain integration.
- Run `dotnet test Cylon.slnx` to detect source compatibility and existing behavior regressions.
- Run `dotnet build Cylon.slnx` and report warnings and errors.
- Confirm every failure leaves state, timestamps, versions, revisions, and events unchanged.
- Confirm public collections and event snapshots cannot mutate aggregate state or historical events.
- Obtain independent review against this plan before integration.

## Delegation and Integration

The coordinator writes planning documents only.
One implementation agent uses a dedicated branch and Git worktree.
That agent requests an independent, read-only review in a separate review worktree.
The reviewer checks actual changes, acceptance criteria, and test evidence.
The implementer corrects failures and requests a fresh review when necessary.
The coordinator integrates only reviewed commits and preserves unrelated changes.
Remove clean temporary worktrees after integration.

## Risks

| Risk | Mitigation |
|---|---|
| Existing dependency validation has multiple entry points. | Cover creation, updates, hierarchy, execution, decomposition, and recovery. |
| Aggregate versions differ from content revisions. | Test multiple edits on one instance and after rehydration. |
| Human-only agreement trusts a supplied actor. | Check actor identity, kind, and active state against context. |
| Existing callers omit plan identity. | Preserve null-plan behavior and run the complete solution suite. |
| Persistence does not yet support plan identity. | Document this domain-only limit without changing storage behavior. |
| Other worktrees contain unrelated persistence work. | Isolate this implementation and do not modify those branches. |

## Scope Limits

Do not modify application contracts, application handlers, API surfaces, infrastructure, or dependencies.
If source compatibility requires such changes, stop and report the specific blocker.
Do not overwrite existing incomplete plans or include unrelated edits to repository instructions.

## Implementation Results

- The merged domain tests passed: 539.
- The merged solution tests passed: 707 across domain (539), application (148), and API (20).
- Solution build succeeded with 0 warnings and 0 errors.
- The feature branch merged current `main` at `5922bff` without conflicts.
- The merge preserved all EF Core migration changes.
- Durable plan storage and linked work-item persistence remain outside this change.
- The prior review covered only the pre-merge diff and does not satisfy the required review.
- Independent review of the merged feature diff passed at `c33e887` in a separate, read-only worktree.
- A fresh review includes this result-recording documentation change.
- No integration was performed.
