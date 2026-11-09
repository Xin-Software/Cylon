---
type: Business Rule
title: Work item versioning
description: A WorkItem version increases by one on the first successful commit of each loaded instance, and not again on later commits.
resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
tags: [domain, work-items, concurrency, versioning]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
verified: { by: process:dotnet-test, at: 2026-11-08T23:00:49Z }
sources:
  - id: workitem
    resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
    title: WorkItem.cs (BumpVersion)
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemMutationTests.cs
    title: WorkItemMutationTests.cs
---

# Rule

The constructor stores the initial version in the private field `_baseVersion`.[^workitem]
`CommitState` calls `BumpVersion` after validation succeeds.
Mutations skip `CommitState` when their requested value is unchanged.

1. When `next.Version > _baseVersion`, the version stays the same. The instance already increased it.
2. When `CurrentState.Version` is `int.MaxValue`, the commit fails with a `ValidationError`.
3. In other cases, the version becomes `CurrentState.Version + 1`.

# Effect

| Step                                   | Version |
|----------------------------------------|---------|
| Load or create item with version 1     | 1       |
| First successful state-changing mutation | 2     |
| Later state-changing mutation             | 2     |
| No-op mutation                            | unchanged |
| Failed mutation                        | No change |
| Load the item again as a new instance  | Starts from the stored value |

The tests confirm this behavior for initial versions 0, 1, 41, and `int.MaxValue - 1`.[^tests]
A failed commit or a no-op does not change the version.

# Purpose (inferred)

The version changes once per unit of work.
A [store](/framework/store.md) can compare the stored version to `_baseVersion` for optimistic concurrency.
No store implementation exists yet.

[^workitem]: WorkItem.cs (BumpVersion)
[^tests]: WorkItemMutationTests.cs
