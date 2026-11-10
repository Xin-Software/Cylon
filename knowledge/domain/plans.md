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
| Agreement fields | Revision, actor, and time must appear together. |
| Timestamps | Creation is nondefault; update and agreement times cannot precede creation. |

`Plan.New` validates rehydrated state and does not emit events.[^plan]
`PlanMutations.Create` creates a version-one, revision-one draft plan.
Plan state does not contain work-item or knowledge-document relationships.

# Mutations

Every mutation receives the expected content revision and a `MutationContext`.[^mutations]
Stale revisions return a validation error before state changes.
Title, body, and checklist changes increase content revision.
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
| `SetChecklistItemChecked` | Checks or unchecks an existing item. |
| `Agree` | Requires an active human whose ID matches the context actor. |
| `WithdrawAgreement` | Requires an agreed plan and matching active human actor. |
| `Close` / `Abandon` | Accepts either nonterminal status. |

Closing and abandonment require neither current agreement nor checklist or work completion.
Agreement preserves `AgreedRevision`, `AgreedBy`, and `AgreedAt` during later content edits.
Reagreement records the current content revision.
Withdrawal clears all three current agreement fields.
Its audit event preserves their former values.
Closed and abandoned plans reject all mutations.

# Events

Plan events derive from `WorkDomainEvent`.[^events]
They record plan identity, actor identity, aggregate version, and occurrence time.
Mutation events preserve old and new values.
Checklist events return defensive copies of both ordered snapshots.

# Application boundary

`Cylon.Application.Contracts.Plans` defines plan messages, read models, and its own `PlanStatus` enum.
Contracts expose GUID values and do not reference domain types.
Application handlers convert contract values, load aggregates through `IStore<Plan, PlanId>`, and add events only after saves succeed.
Plan reads use `PlanReadModel` and paged query contracts.

# Persistence and HTTP

Infrastructure stores plan snapshots in the versioned SQLite `plans` table.
The SQLite store checks aggregate version and snapshot payload in the active transaction.
The schema initializer upgrades prior schema versions without changing existing work item or audit data.
The HTTP API maps plans under `/api/plans`.
Existing-plan mutation routes require one quoted positive `If-Match` aggregate version.
Every existing-plan mutation body must include a positive `expectedRevision`.
Agreement and withdrawal load the configured context actor from persistence.
The domain accepts agreement changes only from an active human actor that matches the server context.
The server does not create actor records.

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

Work-item linking to plans remains outside the current application and API implementation.

[^plan]: Plan.cs
[^mutations]: PlanMutations.cs
[^events]: PlanEvents.cs
