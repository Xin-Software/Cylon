---
type: Domain Aggregate
title: Work item
description: The WorkItem aggregate is a unit of work with a title, status, kind, dependencies, and verification criteria.
resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
tags: [domain, work-items, aggregate]
generated: { by: copilot-sdk/assistant, at: 2026-11-09T00:08:36Z }
verified: { by: process:dotnet-test, at: 2026-11-09T00:08:36Z }
sources:
  - id: workitem
    resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
    title: WorkItem.cs
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemMutationTests.cs
    title: WorkItemMutationTests.cs
  - id: lifecycle-tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemLifecycleTests.cs
    title: WorkItemLifecycleTests.cs
---

# Schema

`WorkItem` lives in the `Cylon.Domain.WorkItems` namespace.[^workitem]
It follows the [aggregate state pattern](/domain/aggregate-state-pattern.md).

| Property               | Type                     | Validation rule                         | Mutable through        |
|------------------------|--------------------------|-----------------------------------------|------------------------|
| `Id`                   | `WorkItemId`             | Nonempty GUID.                          | Not mutable.           |
| `ParentId`             | `WorkItemId?`            | Nonempty GUID when present.             | Not mutable.           |
| `PlanId`               | `PlanId?`                | Nonempty GUID when present. Immutable after creation or hydration. | Not mutable. |
| `Title`                | `string`                 | Not empty and not whitespace.           | `SetTitle`             |
| `Description`          | `string`                 | Not empty and not whitespace.           | `SetDescription`       |
| `Version`              | `int`                    | 0 or more. Not less than the current version. | Automatic. See [versioning](/domain/work-item-versioning.md). |
| `Status`               | `WorkItemStatus`         | Defined enum value. Valid transition.   | Intent operations; internal lifecycle transitions. |
| `Kind`                 | `WorkItemKind`           | Defined enum value.                     | `SetKind`              |
| `Dependencies`         | `WorkItemId[]`           | Nonempty, unique IDs. No self-reference. | `SetDependencies`      |
| `VerificationCriteria` | `VerificationCriterion[]` | Nonnull entries with unique, nonempty IDs, nonblank descriptions, and defined verification methods. | `SetVerificationCriteria` |
| `CreatedAt`            | `DateTimeOffset`         | Not default.                            | Not mutable.           |
| `UpdatedAt`            | `DateTimeOffset?`        | Cannot precede creation or the latest update, or disappear after an update. | State-changing mutations set it from `MutationContext.Now`. |
| `CurrentExecutionId`   | `WorkExecutionId?`       | Nonempty when present; required in `InProgress` and `AwaitingReview` only. | Execution and future review operations. |
| `AttemptCount`         | `int`                    | Nonnegative; positive with a current execution; cannot decrease. | Start execution increments it. |

`WorkItemId` is a `readonly record struct WorkItemId(Guid Value)`.
The aggregate copies input arrays and returns array copies from its public collection properties.
`Done` and `Cancelled` items reject every edit, including unchanged values.
Content changes also reject active executions and pending reviews.
Dependencies do not change `ParentId` and can reference other trees.
`MarkReady`, `Block(reason)`, `Unblock`, and `Cancel(reason)` expose public status intent.
No public status setter can bypass execution or review.

# WorkItemKind

| Value            | Number |
|------------------|--------|
| `General`        | 10     |
| `Discovery`      | 20     |
| `Design`         | 30     |
| `Implementation` | 40     |
| `Documentation`  | 50     |

The value 0 is not defined. Validation rejects it.[^tests]

# WorkItemStatus

See [work item status lifecycle](/domain/work-item-status-lifecycle.md).

# Factory

`WorkItem.New(...)` takes every field and returns `Result<WorkItem>`.
Its final arguments after `updatedAt` are `WorkExecutionId? currentExecutionId`, `int attemptCount`, and optional `PlanId? planId`.
Creation initializes those values to null and zero.
Completion retains the execution reference because it identifies the pending review.
Other statuses disallow a current execution reference but retain a nonnegative historical attempt count.
It validates the state but not a transition.
Use it only to rehydrate a stored work item or to create test fixtures.
It checks local IDs but does not validate a dependency graph or plan existence.
Use `WorkItemMutations.Create` to create a new work item. See [work item mutations](/domain/work-item-mutations.md).
Creation and dependency changes require a snapshot containing all reachable dependency targets.
See [dependency integrity](../../docs/work-item-dependencies.md) for graph validation and concurrent update requirements.
Every dependency edge must connect items with equal plan IDs.
Two null plan IDs match.

# Related

* [Verification criteria](/domain/verification-criteria.md)
* [Work item versioning](/domain/work-item-versioning.md)
* [Work execution](/domain/work-execution.md)
* [Work review](/domain/work-review.md)
* [Work item decomposition](/domain/work-item-decomposition.md)
* [Plan](plans.md)

[^workitem]: WorkItem.cs
[^tests]: WorkItemMutationTests.cs
[^lifecycle-tests]: WorkItemLifecycleTests.cs
