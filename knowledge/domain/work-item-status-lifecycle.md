---
type: State Machine
title: Work item status lifecycle
description: Public intent operations and internal transitions for WorkItem status.
resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
tags: [domain, work-items, state-machine, business-rules]
generated: { by: copilot-sdk/assistant, at: 2026-11-09T00:08:36Z }
verified: { by: process:dotnet-test, at: 2026-11-09T00:08:36Z }
sources:
  - id: workitem
    resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
    title: WorkItem.cs (IsValidNextStatus)
  - id: mutations
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemMutations.cs
    title: WorkItemMutations.cs (intent operations and internal TransitionStatus)
  - id: events
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemEvents.cs
    title: WorkItemEvents.cs (lifecycle events)
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemLifecycleTests.cs
    title: WorkItemLifecycleTests.cs
---

# Statuses

| Status           | Number | Terminal |
|------------------|--------|----------|
| `Backlog`        | 10     | No       |
| `Ready`          | 20     | No       |
| `InProgress`     | 30     | No       |
| `Blocked`        | 40     | No       |
| `AwaitingReview` | 50     | No       |
| `Rejected`       | 70     | No       |
| `Done`           | 80     | Yes      |
| `Cancelled`      | 99     | Yes      |

# Public intent operations

`WorkItemMutations` exposes `MarkReady`, `Block(reason)`, `Unblock`, and `Cancel(reason)`.
It does not expose a public status setter.

| Operation | Allowed transition | Event |
|-----------|--------------------|-------|
| `MarkReady(context)` | `Backlog` → `Ready` | `WorkItemMarkedReady` |
| `Block(reason, context)` | Rejects active executions; existing `Blocked` items return a no-op. | None under current hydration contracts. |
| `Unblock(context)` | `Blocked` → `Ready` | `WorkItemUnblocked` |
| `Cancel(reason, context)` | Non-terminal status without an execution or pending review → `Cancelled` | `WorkItemCancelled` |

`Block` and `Cancel` reject null, empty, and whitespace reasons.
Their events record the reason, old status, and new status.
Repeating `MarkReady`, `Block`, or `Unblock` on its resulting status is a no-op.
No-op calls emit no events and change neither version nor timestamp.
`Done` and `Cancelled` reject every mutation, including no-ops.

# Internal lifecycle transitions

`WorkItemMutations.TransitionStatus` is internal to the domain assembly.
Execution operations prepare complete next states to coordinate status and execution metadata.
The aggregate validator allows these transitions:

| From | Allowed next statuses |
|------|-----------------------|
| `Backlog` | `Ready`, `Cancelled` |
| `Ready` | `InProgress`, `Cancelled` |
| `InProgress` | `AwaitingReview`, `Blocked`, `Cancelled` |
| `AwaitingReview` | `Ready`, `Blocked`, `Rejected`, `Done`, `Cancelled` through review operations only |
| `Rejected` | `InProgress`, `Cancelled` |
| `Blocked` | `Ready`, `Cancelled` |
| `Done` | None |
| `Cancelled` | None |

The internal transition helper emits `WorkItemStatusChanged` when its state remains valid.
It cannot supply or clear execution metadata.
It does not grant application callers a way to bypass execution or review.
Cross-aggregate operations must enforce their execution and review rules before applying prepared states.

`Block`, `Cancel`, and `Unblock` reject items with active executions or pending reviews.
Item-only changes would leave an execution active or discard the required review.
The domain rejects those intents rather than introducing unrequested cross-aggregate cancellation or review behavior.
Existing `Blocked` items without execution references can still return to `Ready`.
Review operations record the required review before they move `AwaitingReview` to `Ready`, `Blocked`, `Rejected`, or `Done`.
Successful criteria all pass before approval to `Done`.
An authoritative hierarchy must also confirm that the parent's child branches are closed.
Cancelled children close their branches; Done child branches cannot contain open descendants.
All content edits and normal decomposition reject active executions and pending reviews.
See [work item decomposition](work-item-decomposition.md).
Failed and abandoned executions cannot become `Done`.

# Creation and rehydration

`WorkItemMutations.Create` always creates a `Backlog` item.
`WorkItem.New` remains the separate rehydration factory and accepts stored statuses.
It requires `currentExecutionId` and `attemptCount` after `updatedAt`.
`InProgress` and `AwaitingReview` require a nonempty reference and a positive count.
All other statuses require a null reference and a nonnegative historical count.
`StartExecution` creates the reference and increments the count.
`CompleteExecution` retains the reference because it identifies the attempt awaiting review.
See [work execution](/domain/work-execution.md) for the operation contracts.

[^workitem]: WorkItem.cs
[^mutations]: WorkItemMutations.cs
[^events]: WorkItemEvents.cs
[^tests]: WorkItemLifecycleTests.cs
