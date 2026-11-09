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

# Application preconditions

Existing-item mutation commands accept a final optional `ExpectedVersion`.
Handlers compare a supplied positive value with the freshly loaded item inside the command transaction.
An omitted value preserves trusted callers that do not send a precondition.
Values at or below zero return `ValidationError`.
A stale value returns `ConcurrencyError` before the handler mutates the item.
The SQLite work-item store also returns `ConcurrencyError` when a loaded item is stale at save time.

# Purpose

The version changes once per unit of work.
Application preconditions reject stale client intent, while the store protects the persisted write.

[^workitem]: WorkItem.cs (BumpVersion)
[^tests]: WorkItemMutationTests.cs
