---
type: C# Type
title: Paged queries
description: PagedQueryCriteria, PagedResponse, and SortDirection contracts for list queries.
resource: ../../libs/Xin.Libs.Framework/Contracts/
tags: [framework, contracts, paging]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: criteria
    resource: ../../libs/Xin.Libs.Framework/Contracts/PagedQueryCriteria.cs
    title: PagedQueryCriteria.cs
  - id: response
    resource: ../../libs/Xin.Libs.Framework/Contracts/PagedResponse.cs
    title: PagedResponse.cs
---

# Schema

`PagedQueryCriteria<TSortBy>` is an abstract record. `TSortBy` must be an `Enum`.[^criteria]

| Property        | Type             | Default                          |
|-----------------|------------------|----------------------------------|
| `SortBy`        | `TSortBy`        | The first value of the enum. It is `virtual`. |
| `SortDirection` | `SortDirection`  | `Ascending`                      |
| `Skip`          | `int?`           | `null`                           |
| `Take`          | `int?`           | `null`                           |

`PagedResponse<T>` is a sealed record.[^response]

| Property               | Type                 | Required |
|------------------------|----------------------|----------|
| `Page`                 | `int`                | Yes      |
| `PageSize`             | `int`                | Yes      |
| `TotalCount`           | `int`                | Yes      |
| `UnfilteredTotalCount` | `int?`               | No       |
| `TotalPages`           | `int`                | Yes      |
| `Items`                | `IReadOnlyList<T>`   | Yes      |

`SortDirection` has two values: `Ascending` and `Descending`.

# Notes

The criteria use `Skip` and `Take`. The response uses `Page` and `PageSize`.
A query handler must convert between the two forms.

Work item lists use `Cylon.Application.Contracts.WorkItems.ListWorkItemsQuery`, not `PagedQueryCriteria<TSortBy>`.
This query directly accepts `Page` and `PageSize`.
Its definition is in `src/Cylon.Application.Contracts/WorkItems/WorkItemContracts.cs`.
The handler returns `PagedResponse<Cylon.Application.Contracts.WorkItems.WorkItemReadModel>`.
Plan lists use `Cylon.Application.Contracts.Plans.ListPlansQuery`, with optional status filtering.
The plan handler returns `PagedResponse<Cylon.Application.Contracts.Plans.PlanReadModel>`.
SQLite applies filtering and pagination before it creates plan contract read models.
Work item and plan readers use stable creation-time and ID ordering.

[^criteria]: PagedQueryCriteria.cs
[^response]: PagedResponse.cs
