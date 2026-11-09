# Work item mutation events

Each work item mutation receives a `MutationContext`.
The context contains the acting `WorkActorId` and the operation time, `Now`.
Callers must provide the time; domain code does not read the system clock.

Creation uses `Now` for `CreatedAt` and emits `WorkItemCreated`.
The creation event contains the full work item snapshot.
It includes the parent, title, description, status, kind, dependencies, criteria, and timestamps.

State-changing mutations set `UpdatedAt` to `Now`.
They emit one specific event with the actor, aggregate identity, aggregate version, and occurrence time.
The occurrence time is `context.Now`.

| Mutation | Event | Values recorded |
|---|---|---|
| Set title | `WorkItemTitleChanged` | Old and new title |
| Set description | `WorkItemDescriptionChanged` | Old and new description |
| Mark ready | `WorkItemMarkedReady` | Old and new status |
| Block | `WorkItemBlocked` | Old and new status, reason |
| Unblock | `WorkItemUnblocked` | Old and new status |
| Cancel | `WorkItemCancelled` | Old and new status, reason |
| Set kind | `WorkItemKindChanged` | Old and new kind |
| Set dependencies | `WorkItemDependenciesChanged` | Old and new dependency snapshots |
| Set verification criteria | `WorkItemVerificationCriteriaChanged` | Old and new criteria snapshots |

Collection snapshots do not share arrays with the mutable arrays exposed by the aggregate.
Event collection properties also return fresh array copies.
An unchanged value returns no event and does not change the version or timestamps.
An invalid context or state change returns a validation error without changing the aggregate.

`AuditEventHandler` receives `Event` and writes each `WorkDomainEvent` to `IAuditLog`.
It rejects other event types so the dispatcher cannot silently skip an event.

Each `AuditEntry` stores an ID, aggregate type and ID, aggregate version, actor, UTC time, event type, schema version, and concrete JSON payload.
The application uses schema version `1`.
The audit log exposes append and read operations only.

## SQLite persistence

Register persistence with `services.AddSqlitePersistence(databasePath)`.
The path must identify a file-backed database.
The registration rejects blank paths and `:memory:`, then resolves the path to an absolute path.

On first resolution, the database initializes schema version 1 in a transaction when `PRAGMA user_version` is 0.
It creates the work item, dependency, and audit tables.
It also creates triggers that reject audit updates, deletes, and replacement inserts for existing entry IDs or sequence values.
Version 1 opens without changing the schema.
Any other nonzero schema version causes initialization to fail.
The implementation does not migrate older schemas.

Work item rows and audit entries use the same SQLite transaction when the application runs them through `IUnitOfWork`.
The unit of work commits only after the operation succeeds.
Committed rows remain in the database file after the process stops.
Failure results, exceptions, and cancellation leave the transaction uncommitted and clear pending events.
SQLite rolls back the uncommitted transaction when the unit of work ends.
Nested commands share the outer transaction and do not create savepoints.
A nested failure marks the outer transaction as failed, even when its caller ignores the failure.

The audit append-only rule comes from SQLite triggers.
These triggers reject normal update and delete statements.
They do not protect the database file against privileged schema or file changes.

`IStore.Add` and `IStore.SaveAsync` require an active unit of work.
They do not create audit entries by themselves.
The application must publish aggregate events through the event dispatcher for `AuditEventHandler` to append audit entries.
Direct store writes therefore form a trusted boundary that can persist aggregate state without a matching audit entry.
`IAuditLog.AppendAsync` also requires an active unit of work.

The store returns independent aggregate snapshots.
It accepts saves only for the exact aggregate instance loaded from that scoped store.
It compares the loaded state with the current database state and rejects stale saves and rehydrated replacements.
Changed saves must advance the version once from the version loaded.
An unchanged repeated save is a no-op.
The store validates the full dependency graph before it adds or saves an aggregate.

The create command adds its creation event to the event sink, and the dispatcher audits it in the same transaction.
Other application handlers must stage their aggregate events to receive the same audit guarantee.

The connection sets `DefaultTimeout` to 30 seconds.
Microsoft.Data.Sqlite retries commands after busy or locked errors until that timeout.
The persistence methods use synchronous SQLite commands, even when their interfaces return `Task`.
The application does not set file permissions or create backups.
The deployment owner must protect and back up the database file.
