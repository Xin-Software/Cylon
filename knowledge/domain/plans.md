---
type: Domain Aggregate
title: Plan
description: A Plan aggregate stores agreed direction, checklist content, lifecycle state, and audit events.
resource: ../../src/Cylon.Domain/Plans/Plan.cs
tags: [domain, plans, aggregate, revisions]
sources:
  - id: plan
    resource: ../../src/Cylon.Domain/Plans/Plan.cs
    title: Plan.cs
  - id: mutations
    resource: ../../src/Cylon.Domain/Plans/PlanMutations.cs
    title: PlanMutations.cs
  - id: events
    resource: ../../src/Cylon.Domain/Plans/PlanEvents.cs
    title: PlanEvents.cs
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/Plans/
    title: Plan domain tests
  - id: contracts
    resource: ../../src/Cylon.Application.Contracts/Plans/PlanContracts.cs
    title: Plans application contracts
  - id: handlers
    resource: ../../src/Cylon.Application/Plans/PlanHandlers.cs
    title: Plans handlers and mappings
  - id: persistence
    resource: ../../src/Cylon.Infrastructure/Persistence/SqlitePlanStore.cs
    title: SQLite plan persistence
  - id: endpoints
    resource: ../../src/Cylon.Api/Plans/
    title: Plans HTTP endpoints
  - id: response
    resource: ../../src/Cylon.Api/Plans/PlanApiResponses.cs
    title: Plan HTTP response mapping
  - id: work-contracts
    resource: ../../src/Cylon.Application.Contracts/WorkItems/WorkItemContracts.cs
    title: Work item application contracts
  - id: work-creation
    resource: ../../src/Cylon.Application/WorkItems/CreateWorkItemHandler.cs
    title: Work item creation handler
  - id: work-endpoint
    resource: ../../src/Cylon.Api/WorkItems/CreateWorkItemEndpoint.cs
    title: Work item creation endpoint
---

# State

`Plan` lives in the `Cylon.Domain.Plans` namespace.[^plan]
`PlanId` and `PlanChecklistItemId` wrap GUID values.
Each checklist item has an ID, text, and checked state.
The aggregate copies checklist arrays during hydration and returns defensive copies.

| Property | Rule |
|---|---|
| `Title` | Cannot be blank. |
| `Body` | Required; an empty string is valid. |
| `Checklist` | IDs are nonempty and unique; item text cannot be blank. |
| `Status` | `Draft = 10`, `Agreed = 20`, `Closed = 80`, or `Abandoned = 99`. |
| `Version` | Nonnegative aggregate version. |
| `Revision` | Positive content revision. |
| Agreement fields | Revision and time must appear together; legacy actor ID and caller attribution are optional. |
| Timestamps | Creation is nondefault; update and agreement times cannot precede creation. |

`Plan.New` validates rehydrated state and does not emit events.[^plan]
`PlanMutations.Create` creates a version-one, revision-one draft plan.
Plan state does not contain work-item or knowledge-document relationships.

# Mutations

Every mutation receives the expected content revision and a `MutationContext`.[^mutations]
Stale revisions return a validation error before state changes.
Title, body, and structural checklist changes increase content revision.
Checklist progress changes do not increase content revision.
Agreement, withdrawal, closure, and abandonment do not increase content revision.
The aggregate version follows the one-increase-per-loaded-instance rule.
No-op content changes and repeated agreement emit no events.

| Operation | Rule |
|---|---|
| `SetTitle` / `SetBody` | Update one content field and emit old/new values. |
| `AddChecklistItem` | Adds a unique item ID and nonblank text. |
| `EditChecklistItem` | Updates existing item text. |
| `RemoveChecklistItem` | Removes an existing item. |
| `ReorderChecklist` | Requires every current item ID exactly once. |
| `SetChecklistItemChecked` | Changes progress without changing content revision. An actual toggle advances aggregate version and emits an audit event. A no-op changes no state or counters and emits no event. |
| `Agree` | Stores caller attribution without a `WorkActor`; legacy actor IDs remain optional history. |
| `WithdrawAgreement` | Requires an agreed plan, accepts caller attribution, and clears current agreement attribution. |
| `Close` / `Abandon` | Accepts either nonterminal status and either caller or legacy actor context. |

Agreement preserves `AgreedRevision`, `AgreedBy`, `AgreedAt`, and caller attribution during later content edits.
Reagreement records the current content revision.
Withdrawal clears all current agreement fields.
The withdrawal event preserves the former revision, legacy actor ID, and agreement time.
The prior agreement event retains its caller attribution in audit history.
Legacy snapshots without caller attribution remain readable.
Their read model reports `unknown` legacy attribution without inferring a role or label from `AgreedBy`.
Closed and abandoned plans reject all mutations.
Creation, content changes, agreement, withdrawal, closure, and abandonment accept caller attribution.
Legacy actor contexts remain supported and do not become caller claims.
Human and agent callers can agree or withdraw without role-based permission checks.
Agreement records a process decision, not authenticated human approval.[^agreement-caller]

# Events

Plan events derive from `WorkDomainEvent`.[^events]
They record plan identity, aggregate version, and occurrence time.
They retain a legacy actor ID when one exists and caller attribution when supplied.
Mutation events preserve old and new values.
Checklist events return defensive copies of both ordered snapshots.

# Application boundary

`Cylon.Application.Contracts.Plans` defines plan messages, read models, and its own `PlanStatus` enum.
Contracts expose GUID values and do not reference domain types.
Application handlers convert contract values, load aggregates through `IStore<Plan, PlanId>`, and add events only after saves succeed.
Plan mutation handlers pass caller attribution without loading or requiring an actor store.
They retain legacy mutation contexts for existing callers without inferring an actor role.
Plan reads use `PlanReadModel` and paged query contracts.

# Persistence and HTTP

Infrastructure stores plan snapshots in the versioned SQLite `plans` table.
New snapshots include caller agreement attribution.
Older snapshots omit that property and retain their agreement IDs, timestamps, versions, and revisions.
Plan reads expose caller attribution or explicit unknown legacy attribution in `agreementAttribution`.
The SQLite store checks aggregate version and snapshot payload in the active transaction.
The schema initializer upgrades prior schema versions without changing existing work item or audit data.
The HTTP API maps plans under `/api/plans`.
Every plan write request requires top-level caller attribution.
The plan routes ignore `X-Cylon-Client` and require the existing `Origin` boundary.
Existing-plan mutation routes require one quoted positive `If-Match` aggregate version.
Every existing-plan mutation body must include a positive `expectedRevision`.
Every plan mutation accepts caller attribution without configured actor lookup.
Plan responses preserve historical `agreedBy` and expose current `agreementAttribution`.

# Work item boundary

`WorkItem.PlanId` is optional and immutable.
Work item creation and rehydration accept the optional plan ID.
Creation event snapshots preserve it.
Normal and recovery decomposition inherit it from the parent.
Dependency edges require equal plan IDs, including every transitive edge.
Two null IDs match, and different roots may depend on each other within one plan.
Hierarchy snapshots also require parent and child plan IDs to match.
Execution prerequisites require the same plan ID.
Domain operations do not check plan existence or status.

`CreateWorkItemCommand` and `POST /api/work-items` accept optional nullable GUID `PlanId` and JSON `planId`, respectively.[^work-linking]
Both default to null, which creates an unlinked item.
The creation handler passes supplied identities to existing domain validation without plan existence or status checks.
Empty GUIDs fail domain validation; malformed HTTP GUIDs fail request parsing.
Neither failure creates an item or audit entry.
Storage, item reads, and creation audits preserve supplied nonempty identities.
The API does not support plan reassignment.

[^plan]: Plan.cs
[^agreement-caller]: `PlanMutations.cs:204-270`; `PlanHandlers.cs:92-109`.
[^mutations]: PlanMutations.cs
[^events]: PlanEvents.cs
[^work-linking]: `WorkItemContracts.cs:11-17`; `CreateWorkItemHandler.cs`; `CreateWorkItemEndpoint.cs`.
