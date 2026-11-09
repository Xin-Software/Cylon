---
type: C# Type
title: Unit of work
description: IUnitOfWork defines the transaction boundary for SQLite work item and audit writes.
resource: ../../libs/Xin.Libs.Framework/IUnitOfWork.cs
tags: [framework, transactions]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: uow
    resource: ../../libs/Xin.Libs.Framework/IUnitOfWork.cs
    title: IUnitOfWork.cs
  - id: ctx
    resource: ../../libs/Xin.Libs.Framework/IUnitOfWorkExecutionContext.cs
    title: IUnitOfWorkExecutionContext.cs
  - id: outside
    resource: ../../libs/Xin.Libs.Framework/IOutsideUnitOfWorkCommand.cs
    title: IOutsideUnitOfWorkCommand.cs
  - id: implementation
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteUnitOfWork.cs
    title: SqliteUnitOfWork.cs
  - id: transaction
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteTransaction.cs
    title: SqliteTransaction.cs
  - id: database
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteDatabase.cs
    title: SqliteDatabase.cs
  - id: store
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteWorkItemStore.cs
    title: SqliteWorkItemStore.cs
  - id: audit
    resource: ../../src/Cylon.Infrastructure/Auditing/SqliteAuditLog.cs
    title: SqliteAuditLog.cs
  - id: registration
    resource: ../../src/Cylon.Infrastructure/ServiceCollectionExtensions.cs
    title: ServiceCollectionExtensions.cs
---

# IUnitOfWork

`IUnitOfWork` has one method:[^uow]

```csharp
Task<Result<T>> ExecuteAsync<T>(
    Func<CancellationToken, Task<Result<T>>> operation,
    CancellationToken cancellationToken = default);
```

`Cylon.Infrastructure` provides file-backed SQLite persistence.
Register it with `services.AddSqlitePersistence(databasePath)`.
The provider rejects blank paths and `:memory:`.

On first resolution, `SqliteDatabase` initializes schema version 1 transactionally when `PRAGMA user_version` is 0.
It accepts schema version 1 and rejects other nonzero versions.
It does not migrate schemas.

The outer call starts a SQLite transaction.
Work item rows and audit entries share that transaction.
The unit of work commits only after the operation succeeds.
Committed rows remain in the database file after the process stops.
Failure results, exceptions, and cancellation leave it uncommitted, so disposing it rolls back the writes.
The unit of work clears the scoped event sink when an operation fails.
It enters the execution context at each transaction level.

Nested commands share the outer transaction and do not use savepoints.
A nested failure marks the transaction as failed, even if its caller ignores the failure.
The outer command then returns a failure and rolls back its writes.

`SqliteWorkItemStore.Add` and `SaveAsync` require an active transaction.
`SaveAsync` accepts only the exact work item instance loaded from that scoped store.
It compares the loaded state with the current row and rejects stale saves and rehydrated replacements.
A changed item must advance one version from its loaded version.
An unchanged repeated save is a no-op.
The store validates the complete dependency graph before it adds or saves an item.
Collection properties return copies.

`SqliteAuditLog.AppendAsync` also requires an active transaction.
Store writes do not automatically create audit entries.
Application handlers must publish their domain events for the dispatcher to append audit records.

The SQLite connection sets `DefaultTimeout` to 30 seconds.
Microsoft.Data.Sqlite retries commands after busy or locked errors until that timeout.
The persistence methods use synchronous SQLite commands, even when their interfaces return `Task`.

# IUnitOfWorkExecutionContext

`UnitOfWorkExecutionContext` stores the depth in an `AsyncLocal<int>`.[^ctx]

* `Depth` returns the current depth.
* `Enter()` adds 1 to the depth and returns an `IDisposable`.
* Disposing the scope restores the earlier depth. A second dispose does nothing.

The [command pipeline](/framework/command-pipeline.md) uses the depth to find nested commands.
The SQLite unit of work calls `Enter()` for top-level and nested commands.

# Opting out

A command that implements `IOutsideUnitOfWorkCommand` skips the unit of work.[^outside]
The command still passes through the other middlewares.
SQLite `Add`, `SaveAsync`, and audit `AppendAsync` operations fail without an active unit of work.
SQLite loads and audit reads do not require an active transaction.

[^uow]: IUnitOfWork.cs
[^ctx]: IUnitOfWorkExecutionContext.cs
[^outside]: IOutsideUnitOfWorkCommand.cs
