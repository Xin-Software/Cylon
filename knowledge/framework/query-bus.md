---
type: C# Type
title: Query bus
description: IQueryBus resolves the query handler and calls it directly, with no middleware.
resource: ../../libs/Xin.Libs.Framework/IQueryBus.cs
tags: [framework, cqrs, queries]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: bus
    resource: ../../libs/Xin.Libs.Framework/IQueryBus.cs
    title: IQueryBus.cs
  - id: query
    resource: ../../libs/Xin.Libs.Framework/IQuery.cs
    title: IQuery.cs
  - id: handler
    resource: ../../libs/Xin.Libs.Framework/IQueryHandler.cs
    title: IQueryHandler.cs
---

# Contracts

| Type                              | Role                                                    |
|-----------------------------------|---------------------------------------------------------|
| `IQuery<TResult>`                 | Marker interface for a query.[^query]                   |
| `IQueryHandler<TQuery, TOut>`     | Handles one query type. Returns `Task<Result<TOut>>`.[^handler] |
| `IQueryBus`                       | Entry point: `GetAsync<TQuery, TOut>(query, ct)`.       |

# Behavior

`QueryBus.GetAsync` resolves one `IQueryHandler<TQuery, TOut>` and calls it.[^bus]
Queries do not pass through middleware.
Queries do not run in a [unit of work](/framework/unit-of-work.md).
Queries do not dispatch [events](/framework/events.md).

Use [paged queries](/framework/paged-queries.md) for list queries.

# Work item queries

`src/Cylon.Application.Contracts/WorkItems/WorkItemContracts.cs` defines the public queries and read models.
Import `Cylon.Application.Contracts.WorkItems` instead of `Cylon.Application.WorkItems` for these types.
`GetWorkItemQuery(Guid WorkItemId)` returns `WorkItemReadModel`.
`ListWorkItemsQuery` accepts contract status and kind enums, with an optional GUID parent ID.
It returns `PagedResponse<WorkItemReadModel>`.

Handlers remain in `src/Cylon.Application/WorkItems/`.
`ContractMappings.ToContract(WorkItem)` supplies the shared read-model projection.
`SqliteWorkItemReader` filters, counts, orders, and pages inside SQLite before applying that projection.
Its persistence port remains `Cylon.Application.WorkItems.IWorkItemReadStore`.
The port uses domain filter values internally and returns contract read models.

[^bus]: IQueryBus.cs
[^query]: IQuery.cs
[^handler]: IQueryHandler.cs
