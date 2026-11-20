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

On first resolution, `SqliteDatabase` initializes empty version 0 files and upgrades supported schemas in a transaction.
The current schema version is 13.
It rejects version 0 files with existing tables because they lack metadata.
Version 1 upgrades without changing item, dependency, or audit rows.
Version 2 upgrades without changing existing items, dependencies, executions, actors, profiles, or audit rows.
Version 3 adds immutable work review storage.
Existing knowledge and plan migrations upgrade supported version 4 and 5 layouts through version 6.
Version 7 changes only audit storage.
It permits nullable actor IDs and adds nullable attribution JSON.
The migration preserves historical audit columns, raw payloads, sequence values, and the sequence counter.
It restores the existing append-only triggers within the initialization transaction.
Version 8 makes execution actor IDs optional and removes their actor foreign key.
Version 9 makes review executor and reviewer IDs optional and removes their actor foreign keys.
Version 10 adds the audit aggregate lookup index.
Version 11 added submitted-import preview and provenance tables with a provenance document index.
Version 12 validates the version 11 import schema, then removes its preview and provenance tables.
Version 13 drops and recreates the Knowledge tables once.
The migration deletes existing Knowledge data but preserves plans, work items, and other non-Knowledge data.
Back up the database before the first startup that applies this migration.
Plan, execution, review, knowledge revision, and audit snapshots preserve caller attribution.
Legacy records without caller attribution remain readable.
Databases at version 11 or 12 upgrade to version 13 during initialization.
Unsupported versions fail.
The initializer compares normalized table, safety trigger, and required index SQL against supported definitions before initialization commits.
The known definitions include required columns, keys, uniqueness, foreign keys, and `CHECK` constraints.
Incomplete supported schemas fail without schema or version changes.
Named no-op safety triggers also fail.
Schema validation detects malformed databases and does not provide privileged-user tamper protection.
It supports known generated schema layouts, not arbitrary equivalent SQL definitions.
`SqliteDatabase` remains the only schema owner.
It uses direct SQL only for schema creation, migration, validation, PRAGMA commands, and safety triggers.
The persistence context never calls `EnsureCreated`, `EnsureDeleted`, or EF migrations.

The scoped `SqlitePersistenceContext` maps eight infrastructure models.
Each model and its EF configuration share one file under `Cylon.Infrastructure.Persistence.Models`.
Runtime aggregate, audit, and query reads and writes use EF Core.
The stores flush writes when they need immediate visibility or constraint failures.
They retain lowercase GUID text and round-trip timestamp text in existing columns and JSON payloads.
The work item and plan readers translate JSON filters, totals, chronological ordering, and paging into SQLite queries.
It orders creation times with SQLite `julianday` and breaks ties by descending binary ID.

The outer call starts a SQLite transaction.
Plans, work items, executions, reviews, actors, agent profiles, and audit entries share that transaction.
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
It compares the loaded state with the current row and returns `ConcurrencyError` for stale saves.
The store retains the exact loaded JSON for payload concurrency comparisons.
An unchanged legacy payload remains unchanged, including omitted execution metadata fields.
It rejects rehydrated replacements.
A changed item must advance one version from its loaded version.
An unchanged repeated save is a no-op.
The store validates the complete hierarchy before it adds or saves an item.
It checks containment, dependencies across trees, parent IDs, and combined completion waits.
Collection properties return copies.

`SqliteAuditLog.AppendAsync` also requires an active transaction.
Store writes do not automatically create audit entries.
Application handlers must publish their domain events for the dispatcher to append audit records.
Execution start and completion handlers publish execution and item events in this transaction.
Actor and profile provisioning handlers publish their factory events.
Review handlers load the authoritative reviewer, item, and completed execution.
Successful review also loads the complete stored hierarchy within the same transaction.
Review insertion, item update, and both audit events commit together.
Normal decomposition inserts all children, saves the parent, and appends every creation event within that transaction.
The basic failure-review command still rejects `Decompose`.
`RecordFailedWorkReviewAndDecomposeCommand` atomically inserts recovery children, saves parent prerequisites, and records the immutable review.
The dispatcher appends every recovery event in domain order.
Review payloads preserve immutable `RecoveryChildIds`; schema 3 needs no additional structural migration.
Legacy non-decomposition payloads without child IDs hydrate an empty array.
The plan store checks loaded-instance provenance, identity, version, and payload through compare-and-swap updates.
It returns `ConcurrencyError` when the expected version or snapshot is stale.
The execution store checks loaded-instance provenance, identity, version, and payload through compare-and-swap updates.
It permits only completion changes and treats repeated unchanged saves as no-ops.
SQLite triggers prevent completed execution updates and all execution deletes or replacements.
Schema version 3 adds immutable review rows, unique execution links, and review mutation prevention triggers.
Schema version 4 adds the plan snapshot table without changing existing rows.
Saved snapshot caches clear at transaction end, including rollback.

The SQLite connection sets `DefaultTimeout` to 30 seconds.
Microsoft.Data.Sqlite retries commands after busy or locked errors until that timeout.
Persistence methods use synchronous EF Core calls, even when their interfaces return `Task`.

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
