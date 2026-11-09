---
type: C# Type
title: Store
description: IStore<T, TId> is the generic persistence interface for aggregates.
resource: ../../libs/Xin.Libs.Framework/IAggregateStore.cs
tags: [framework, persistence]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: store
    resource: ../../libs/Xin.Libs.Framework/IAggregateStore.cs
    title: IAggregateStore.cs
  - id: hierarchy
    resource: ../../src/Cylon.Application/WorkItems/IWorkItemHierarchyStore.cs
    title: IWorkItemHierarchyStore.cs
  - id: items
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkItemStore.cs
    title: SqliteWorkItemStore.cs
  - id: reviews
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkReviewStore.cs
    title: SqliteWorkReviewStore.cs
  - id: plans
    resource: ../../src/Cylon.Infrastructure/Persistence/SqlitePlanStore.cs
    title: SqlitePlanStore.cs
  - id: plan-reader
    resource: ../../src/Cylon.Infrastructure/Persistence/SqlitePlanReader.cs
    title: SqlitePlanReader.cs
---

# Contract

The interface is `IStore<T, TId>`. The file name is `IAggregateStore.cs`.[^store]

| Member                    | Returns                | Purpose                       |
|---------------------------|------------------------|-------------------------------|
| `Add(T item)`             | `Result<Unit>`         | Tracks a new aggregate.       |
| `LoadAsync(TId id, ct)`   | `Task<Result<T>>`      | Loads an aggregate by ID.     |
| `SaveAsync(T item, ct)`   | `Task<Result<Unit>>`   | Saves a changed aggregate.    |

# Notes

* `AddSqlitePersistence(path)` registers stores for plans, work items, executions, actors, agent profiles, and immutable reviews.
* Loads return independent validated snapshots.
* Writes require an active [unit of work](/framework/unit-of-work.md).
* Saves require the exact instance loaded from that scoped store.
* Changed saves advance one version and compare the expected version and payload with the stored row.
* Plan saves return `ConcurrencyError` for stale aggregate versions or snapshots.
* Stale and reconstructed saves fail.
* Unchanged repeated saves succeed without writing.
* Completed executions and agent profiles are immutable.
* Reviews are immutable and unique by execution ID.
* Review insertion verifies its execution outcome, item link, executor link, and completion time.
* Recovery review insertion also verifies child parent links and persisted prerequisite links.
* Review JSON snapshots preserve immutable `RecoveryChildIds` after reopening.
* Missing legacy child IDs hydrate empty only when the review does not specify decomposition.
* Actor kind and profile links remain fixed.
* Deactivated actors cannot reactivate.
* Stores do not publish audit events automatically.
* Application commands must publish factory or mutation events within their transaction.
* `SqlitePlanReader` filters and pages plan snapshots in SQLite before contract projection.

# Complete hierarchy

`IWorkItemHierarchyStore` shares the scoped item store and transaction.[^hierarchy]
`LoadAsync(ct)` requires an active transaction and returns a complete `WorkItemHierarchySnapshot`.
The SQLite implementation scans all item rows, including dependency endpoints across trees.[^items]
It checks row identity and version against each hydrated payload before deriving the authoritative inventory.
The full scan is intentional at the current scale.
Application approval never accepts caller-selected children or inventory IDs.

`AddRange(WorkItem[])` validates the entire proposed hierarchy, including parent IDs, before insertion.
It inserts all item rows before their dependency links.
The normal item `Add` and `SaveAsync` methods also validate the full hierarchy.
This protects combined completion waits even when domain callers use the older dependency-only graph overload.
The decomposition handler assigns fresh child IDs and saves parent, children, links, and events within one transaction.
The recovery handler uses `ReviewFailedExecutionAndDecompose` to validate the proposed parent and all children before writes.
It inserts children first, then saves parent prerequisites against the final stored hierarchy.
It inserts the immutable review after the child and parent writes.
The dispatcher preserves the domain review, decomposition, creation, and dependency event order.
Schema 3 requires no structural migration for the optional legacy JSON field.
See [work item auditing](../../docs/work-item-auditing.md) for command contracts.

[^store]: IAggregateStore.cs
[^hierarchy]: IWorkItemHierarchyStore.cs
[^items]: SqliteWorkItemStore.cs
[^reviews]: SqliteWorkReviewStore.cs
