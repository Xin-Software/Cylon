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
---

# Contract

The interface is `IStore<T, TId>`. The file name is `IAggregateStore.cs`.[^store]

| Member                    | Returns                | Purpose                       |
|---------------------------|------------------------|-------------------------------|
| `Add(T item)`             | `Result<Unit>`         | Tracks a new aggregate.       |
| `LoadAsync(TId id, ct)`   | `Task<Result<T>>`      | Loads an aggregate by ID.     |
| `SaveAsync(T item, ct)`   | `Task<Result<Unit>>`   | Saves a changed aggregate.    |

# Notes

* No implementation exists in the repository.
* Use `NotFoundError` from [error types](/results/error-types.md) when `LoadAsync` finds nothing. This is a recommendation.
* The [work item version](/domain/work-item-versioning.md) supports optimistic concurrency in a future store. This is an inference.

[^store]: IAggregateStore.cs
