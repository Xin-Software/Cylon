---
type: Domain Operation
title: Work item mutations
description: WorkItemMutations.Create, field mutations, and status intent operations.
resource: ../../src/Cylon.Domain/WorkItems/WorkItemMutations.cs
tags: [domain, work-items, events]
generated: { by: copilot-sdk/assistant, at: 2026-11-09T00:08:36Z }
sources:
  - id: mutations
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemMutations.cs
    title: WorkItemMutations.cs
  - id: events
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemEvents.cs
    title: WorkItemEvents.cs
  - id: context
    resource: ../../src/Cylon.Domain/MutationContext.cs
    title: MutationContext.cs
  - id: caller-attribution
    resource: ../../src/Cylon.Domain/CallerAttribution.cs
    title: Caller attribution values and validation
  - id: event-base
    resource: ../../src/Cylon.Domain/WorkDomainEvent.cs
    title: WorkDomainEvent.cs
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemMutationTests.cs
    title: WorkItemMutationTests.cs
  - id: caller-tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/CallerWorkItemMutationTests.cs
    title: CallerWorkItemMutationTests.cs
  - id: lifecycle-tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemLifecycleTests.cs
    title: WorkItemLifecycleTests.cs
  - id: graph
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemDependencyGraph.cs
    title: WorkItemDependencyGraph.cs
  - id: graph-tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemDependencyGraphTests.cs
    title: WorkItemDependencyGraphTests.cs
---

# Mutation context

Work item operations accept either a legacy actor ID or caller attribution in `MutationContext`.
Caller contexts use `MutationContext.ForCaller` and require `AttributionSource.Caller`.
The domain does not require caller attribution to identify a registered actor.
Callers supply a human or agent kind and an optional nonblank descriptive label.
Labels do not require uniqueness, registration, or identity lookup.
The claim does not authenticate identity or grant role-based permissions.[^caller-attribution]
Legacy contexts retain their actor ID and existing call sites.
Create uses `context.Now` for `CreatedAt`.
State-changing mutations use `context.Now` for `UpdatedAt`.
Invalid contexts return a validation error without changing the aggregate.
Context times cannot precede the item's latest update or creation, including during no-op calls.
The domain does not obtain the current time itself.

# Operations

These item-only operations return `Result<(WorkItem, Event[])>`.[^mutations]
Decomposition also returns the created child items. See [work item decomposition](work-item-decomposition.md).
No-op mutations return the same item and an empty event array.
They do not change `UpdatedAt` or `Version`.
`Done` and `Cancelled` items reject all mutations, including no-ops.
Dependency IDs must be nonempty and unique. An item cannot depend on itself.
Criterion IDs must be nonempty and unique within the item.

| Operation | Changes | Event on change |
|-----------|---------|-----------------|
| `Create(parentId, title, description, kind, dependencies, verificationCriteria, dependencyGraph, context, planId = null)` | Creates a `Backlog` item. | `WorkItemCreated` |
| `SetTitle(title, context)` | `Title` | `WorkItemTitleChanged` |
| `SetDescription(description, context)` | `Description` | `WorkItemDescriptionChanged` |
| `MarkReady(context)` | `Backlog` → `Ready` | `WorkItemMarkedReady` |
| `Block(reason, context)` | Rejects active executions; existing `Blocked` items return a no-op. | None under current hydration contracts. |
| `Unblock(context)` | `Blocked` → `Ready` | `WorkItemUnblocked` |
| `Cancel(reason, context)` | Non-terminal status without an execution or pending review → `Cancelled` | `WorkItemCancelled` |
| `SetKind(kind, context)` | `Kind` | `WorkItemKindChanged` |
| `SetDependencies(dependencies, dependencyGraph, context)` | `Dependencies` | `WorkItemDependenciesChanged` |
| `SetVerificationCriteria(criteria, context)` | `VerificationCriteria` | `WorkItemVerificationCriteriaChanged` |

`Block` and `Cancel` require a non-empty reason.
Their events record the reason and the old and new statuses.
All content setters reject active executions and pending reviews, including no-op calls.
The hierarchy overload of `SetDependencies` also rejects combined containment and prerequisite deadlocks.
These item-only operations do not set `InProgress`, `AwaitingReview`, `Rejected`, or `Done`.
Separate [execution operations](/domain/work-execution.md) set `InProgress` and `AwaitingReview`.
They prepare validated states before applying cross-aggregate changes.
The internal `TransitionStatus` helper cannot supply or clear execution metadata.
`Block`, `Cancel`, and `Unblock` reject active executions and pending reviews.
These guards prevent item-only changes from leaving executions active or discarding required reviews.

# Create defaults

`Create` and `SetDependencies` require an explicit `WorkItemDependencyGraph`.
Construct it from `IEnumerable<WorkItem>` with complete dependency lists for every reachable target.
The graph snapshots those lists and plan identities independently of `ParentId`.
Every edge must connect items with equal plan IDs, including transitive edges.
Pass the target's plan ID when the target is not in the graph snapshot.
Two null plan IDs match.
Validation substitutes proposed edges for the target's stored edges.
It rejects missing reachable targets and cycles anywhere in the reachable graph.
Cycle errors identify the involved IDs.
Unreachable cyclic components do not block the operation.
Dependency no-ops still validate the graph.

See [dependency integrity](../../docs/work-item-dependencies.md) for concurrency requirements.
The domain cannot provide serializable graph updates.
The application must protect graph reads, validation, persistence, and target existence together.
Separate optimistic checks on target versions do not prevent cross-item write skew.

`Create` sets these values:

* `Id` is a new `WorkItemId` from [GuidFactory](/framework/guid-factory.md).
* `Version` is 1.
* `Status` is `Backlog`.
* `CreatedAt` is `context.Now`.
* `UpdatedAt` is `null`.
* `CurrentExecutionId` is `null`.
* `AttemptCount` is zero.
* `PlanId` is the optional supplied plan identity.

`WorkItem.New(...)` is the separate rehydration factory.
It accepts non-`Backlog` statuses because it restores persisted state.

# Events

Every work item event derives from `WorkDomainEvent`.
It records the aggregate ID and type, version, and `OccurredAtUtc`.
Legacy contexts retain actor IDs; caller contexts snapshot supplied attribution without an actor ID.
Legacy serialization omits attribution, and caller serialization omits the absent actor ID.
The audit handler preserves legacy payload version 1 and uses version 2 for caller events.
The occurrence time equals `MutationContext.Now`.
`WorkItemCreated` carries a full creation snapshot.
The snapshot includes the optional `PlanId`.
Each change event carries the old and new values.
Collection values use separate array snapshots from the aggregate.
Collection event properties return a fresh array on every read.
Changing a returned array cannot change later event serialization.

# Tested behavior

The tests confirm these rules:[^tests]

* A state-changing mutation returns the same `WorkItem` instance and exactly one specific event.
* A failed mutation returns no item, no events, and leaves the state unchanged.
* A mutation with an unchanged value returns no event and changes neither version nor timestamp.
* Input sequences are copied to new arrays. Later changes to the input do not affect the item.
* A `null` sequence on an editable item throws `ArgumentNullException`.
* Terminal items reject edits before materializing sequences, including null inputs.
* State-changing mutations set `UpdatedAt` from the supplied context.
* Lifecycle intent methods enforce their allowed transitions, reasons, and terminal immutability.
* Caller contexts record human or agent claims on ordinary work-item events without an actor ID.[^caller-tests]

[^mutations]: WorkItemMutations.cs
[^caller-attribution]: `CallerAttribution.cs:30-40`; `MutationContext.cs`.
[^events]: WorkItemEvents.cs
[^tests]: WorkItemMutationTests.cs
[^caller-tests]: CallerWorkItemMutationTests.cs
[^lifecycle-tests]: WorkItemLifecycleTests.cs
