# Work item mutation events

Each work item mutation receives a `MutationContext`.
Audited API writes use caller attribution and server time.
Legacy domain overloads still accept `WorkActorId` values for historical compatibility.
Domain code does not read the system clock.

Creation uses `Now` for `CreatedAt` and emits `WorkItemCreated`.
The creation event contains the full work item snapshot.
It includes the parent, title, description, status, kind, dependencies, criteria, and timestamps.

State-changing mutations set `UpdatedAt` to `Now`.
They emit a specific event with attribution, aggregate identity, aggregate version, and occurrence time.
Legacy events retain their actor IDs.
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
| Decompose | `WorkItemDecomposed`, then child `WorkItemCreated` events | Parent state and full child snapshots |
| Record review | `WorkReviewRecorded`, then `WorkItemReviewRecorded` | Execution, optional legacy reviewer, caller attribution, criteria, recovery, and resulting item status |

Collection snapshots do not share arrays with the mutable arrays exposed by the aggregate.
Event collection properties also return fresh array copies.
An unchanged value returns no event and does not change the version or timestamps.
An invalid context or state change returns a validation error without changing the aggregate.

`AuditEventHandler` receives `Event` and writes work and knowledge domain events to `IAuditLog`.
It rejects other event types so the dispatcher cannot silently skip an event.

Each `AuditEntry` stores its ID, aggregate type, aggregate ID, aggregate version, and nullable legacy actor ID.
It also stores attribution, UTC time, event type, schema version, and concrete JSON payload.
Legacy events retain payload version `1` and their existing actor fields.
The audit log exposes append and read operations only.

## Caller audit foundation

Work event constructors accept `MutationContext.ForCaller(attribution, serverTime)` without requiring a legacy actor ID.
Knowledge event constructors provide the same context overload alongside their existing `KnowledgeMutationContext` overloads.
The events snapshot the supplied claims and operation time.
The audit handler writes caller events with payload version `2`.
Caller events include `Attribution` and omit absent legacy actor fields during serialization.
Caller labels need not contain GUIDs, and callers may omit labels.
The `human` and `agent` claims and optional labels remain unverified and grant no permissions.

Audit entries store caller kind, label, and source without actor lookups or role inference.
Their legacy `ActorId` is nullable.
Historical entries without claims project unknown legacy attribution.
They retain their original actor IDs and raw event JSON.
The handler never rewrites historical payloads to add claims.

Application handlers and persistence now support caller-attributed reviews without actor lookups.
Review snapshots retain nullable legacy reviewer fields and separate caller attribution.
Legacy review snapshots preserve their reviewer IDs and historical self-review values.
Schema version 9 removes review actor foreign keys without rewriting historical payloads.
Execution starts, completions, and reviews retain separate attribution claims.
Completion and review do not replace the original start claim or immutable provider and model snapshots.
New reviews leave `IsSelfReview` null.
Historical self-review Booleans remain legacy claims, not verified identity or reviewer independence.
Unknown legacy attribution uses `kind: "unknown"`, a null label, and `source: "legacy"`.

## SQLite persistence

Register persistence with `services.AddSqlitePersistence(databasePath)`.
The path must identify a file-backed database.
The registration rejects blank paths and `:memory:`, then resolves the path to an absolute path.

On first resolution, the database initializes an empty file and upgrades supported schemas transactionally through version 10.
Version 0 with existing tables fails because version metadata is missing.
Version 1 upgrades without changing existing item, dependency, or audit rows.
Version 2 upgrades without changing existing execution, actor, profile, item, dependency, or audit rows.
Versions 3 through 6 upgrade through the existing knowledge and plan migrations before the audit migration.
Versions 7 and 8 upgrade through version 9 without changing historical audit payloads.
Versions 7 through 9 upgrade through the execution, review, and audit lookup migrations as needed.
Version 10 indexes audit entries by aggregate type, aggregate ID, and sequence without changing stored rows.
Knowledge revision history uses this index to read one document's audit claims without scanning unrelated entries.
Databases already at version 10 open without schema changes.
Unsupported schema versions fail.
Before migration, the initializer validates the complete declared source schema.
It validates supported existing schemas before committing initialization.
It compares normalized table and safety trigger SQL with the exact definitions generated for supported schema versions.
Version 10 also validates the audit lookup index definition.
This includes column types, nullability, primary keys, uniqueness, foreign keys, and required `CHECK` constraints.
Missing source tables or constraints fail without changing the schema or version.
Named no-op replacement triggers also fail initialization without changes.
These checks detect malformed schemas; they do not protect against privileged schema or file changes.
The initializer supports the known generated definitions, not arbitrary equivalent SQL or externally modified table layouts.
The schema includes work items, dependencies, audit entries, executions, actors, agent profiles, and reviews.
It also creates triggers that reject audit updates, deletes, and replacement inserts for existing entry IDs or sequence values.
Schema 7 allows nullable audit actor IDs and stores caller attribution.
Schema 8 allows caller-only execution snapshots without an actor foreign key.
Schema 9 allows caller-only review snapshots without actor foreign keys.
The migrations preserve historical IDs, payloads, sequence values, and pending work.
Initialization validates exact version-specific table definitions and safety triggers before committing.
Execution triggers reject completed-row updates and all execution deletes or replacement inserts.
Review triggers reject updates, deletes, and replacement inserts.
Each execution can have only one review.

Items, executions, reviews, actors, profiles, and audit entries share one SQLite transaction through `IUnitOfWork`.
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
The item store validates the complete hierarchy before it adds or saves an aggregate.
It checks parent references, dependencies, containment cycles, dependency cycles, and combined completion waits.

The item, actor, and profile creation commands publish their factory events.
Execution start and completion commands publish both execution and item events.
Review commands publish the immutable review event and the changed item event.
Decomposition commands publish the parent event followed by each child creation event.
The dispatcher audits these events in the same transaction.
Other application handlers must stage their aggregate events to receive the same audit guarantee.

## Authoritative hierarchy and atomic decomposition

`IWorkItemHierarchyStore.LoadAsync` reads every stored item inside the active transaction.
It verifies each row identity and version against its payload.
It builds the hierarchy inventory from those verified rows.
This includes dependencies across separate trees.
The complete snapshot costs one full item scan at the current application scale.
The application never accepts a caller-selected child subset for parent approval.

`DecomposeWorkItemCommand(WorkItemId, Children, Context)` accepts flat `WorkItemChildSpecification` values.
Import both types from `Cylon.Application.Contracts.WorkItems`.
The command accepts GUID identities and `Cylon.Application.Contracts.MutationContext`.
It accepts an optional final `int? ExpectedVersion = null`.
Child IDs act as temporary references within the command.
The handler assigns fresh IDs with `GuidFactory.New`.
It remaps child parent references and child dependencies to those new IDs.
External parent and dependency IDs retain their stored identities.
The `WorkItemIdsResponse.Ids` array contains the actual child GUIDs in specification order.

The domain validates the complete proposed hierarchy before changing the parent.
`AddRange` validates all existing and proposed items before it inserts them.
It inserts every child row before writing dependency links.
The handler saves the loaded parent and dispatches all events within the same transaction.
Invalid children, storage errors, or audit errors roll back parent, children, dependency links, and audit entries together.
Normal decomposition cannot change an item with an active execution or a pending review.
The basic failure-review command rejects `Decompose` because it cannot create the required children.

## Atomic failure recovery

Import `Cylon.Application.Contracts.WorkReviews` for `RecordFailedWorkReviewAndDecomposeCommand`.
The command receives `WorkItemId`, `ExecutionId`, `Cause`, `Recommendation`, `RecoveryReason`, `ResolutionIsClear`, `Children`, and `Context`.
Item and execution IDs are GUIDs, and `Context` uses `Cylon.Application.Contracts.MutationContext`.
`Children` contains contract `WorkItemChildSpecification` values from `Cylon.Application.Contracts.WorkItems`.
The command returns `WorkReviewIdResponse` with the new review GUID in `Id`.
Use that GUID to load the review and obtain its generated `RecoveryChildIds` in specification order.
These IDs replace each temporary child reference in the submitted specifications.
Recovery accepts only direct children of the reviewed item.

The handler loads the authoritative item, completed execution, and complete hierarchy within one unit of work.
The execution must match the item's current failed or abandoned attempt.
The domain requires a clear resolution and nonblank cause, recommendation, and recovery reason.
It validates all children and the final parent prerequisite graph before changing any aggregate.
Recovery preserves old prerequisites and adds every recovery child as a prerequisite.
The parent returns to `Ready`, clears its execution reference, and retains its historical attempt count.

The handler first inserts all children through `AddRange`.
It then saves the loaded parent against the complete hierarchy, including the newly inserted children.
It finally inserts the immutable review.
The review store verifies each recovery child exists under that parent and appears in its prerequisite links.
All writes share the command transaction.

The dispatcher writes these audit events in domain order:

1. `WorkReviewRecorded`
2. `WorkItemReviewRecorded`
3. `WorkItemDecomposed`
4. Each child `WorkItemCreated`, in specification order
5. `WorkItemDependenciesChanged`

The review event retains the exact cause, recommendation, reason, criterion snapshots, caller attribution, and recovery child IDs.
New reviews do not derive self-review from caller kind or label.
The decomposition event retains full child snapshots.
The dependency event retains the exact old and new prerequisite arrays.
Every parent event uses the same final parent version and context time.

Schema 3 needs no structural migration for `RecoveryChildIds`.
The review JSON payload stores this immutable array.
Older non-decomposition review payloads without this property hydrate an empty array.
Decomposition payloads without required child IDs fail hydration.
Reopening the database preserves child parent links, sibling dependencies, review links, and audit order.

Child insert errors, parent save errors, review insert errors, and later audit failures roll back every recovery write.
Malformed child data or completion deadlocks fail before persistence.
Unfinished recovery children prevent another parent execution from starting.
Each prerequisite child must reach `Done` through an approved review before the parent can retry.
Cancelled prerequisites do not satisfy this execution gate.
See [work recovery](work-recovery.md) for the domain contract.

The connection sets `DefaultTimeout` to 30 seconds.
Microsoft.Data.Sqlite retries commands after busy or locked errors until that timeout.
Runtime persistence uses one scoped `SqlitePersistenceContext` with EF Core.
Seven table models reside in `Cylon.Infrastructure.Persistence.Models`.
Each model file includes its EF configuration.
The context shares one transaction across aggregate writes, dependency changes, and audit appends.
Stores flush writes immediately to preserve visibility and constraint checks.
Runtime reads and writes use EF Core queries and model operations.
The existing initializer alone owns schema creation, migration, and validation.
Handwritten SQL remains only for those schema operations, PRAGMA commands, and safety triggers.
The context does not create, delete, or migrate the schema.
Persistence methods use synchronous EF Core calls, even when their interfaces return `Task`.
The application does not set file permissions or create backups.
The deployment owner must protect and back up the database file.
