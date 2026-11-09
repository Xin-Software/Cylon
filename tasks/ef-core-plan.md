# EF Core persistence migration

## Goal

Replace infrastructure data-access SQL with EF Core.
Keep domain aggregates separate from persistence models.
Preserve current database files, application interfaces, and API behavior.

## Confirmed decisions

- Use the namespace `Cylon.Infrastructure.Persistence.Models`.
- Put each table model and its `IEntityTypeConfiguration<T>` implementation in the same file.
- Allow handwritten SQL only for schema migration, schema validation, PRAGMA commands, and safety triggers.
- Preserve the existing domain plan and task list.
- Keep SQLite as the database provider.

## Baseline

The coordinator inspected commit `d60ac83`.
The coordinator ran `dotnet test Cylon.slnx --no-restore --verbosity minimal`.
All 672 tests passed: 506 domain tests, 146 application tests, and 20 API tests.
The source already references EF Core and its SQLite provider.
The central package file already defines their versions.
Do not upgrade packages for this migration.

## Current surfaces

| Surface | Current responsibility | Migration |
|---------|------------------------|-----------|
| `SqliteDatabase` | Versioned initialization, validation, and triggers | Retain permitted schema SQL |
| `SqliteTransaction` | Connection, transaction, gate, and saved snapshots | Share one scoped EF context |
| `SqliteUnitOfWork` | Commit, rollback, nested failures, and event cleanup | Preserve behavior with EF transactions |
| `SqliteWorkItemStore` | Items, dependencies, hierarchy checks, and concurrency | Use mapped entities and LINQ |
| `SqliteSnapshotStore` | Shared snapshot persistence and provenance | Replace SQL hooks with typed entity operations |
| Actor and profile stores | Actor validation and immutable profiles | Preserve validation and payload formats |
| Execution store | Attempts, snapshots, and completion | Preserve uniqueness and immutable completion |
| Review store | Immutable reviews and recovery validation | Replace queries and joins with LINQ |
| `SqliteAuditLog` | Append-only writes and sequence-ordered reads | Use mapped audit entities |
| `SqliteWorkItemReader` | JSON filters, totals, ordering, and paging | Use server-translated EF queries |
| Service registration | Shared scoped stores and unit of work | Register the scoped context without changing public registration |

## Table models

Create one infrastructure model file for each existing table.
Each file must also contain its configuration class.

| Table | Model |
|-------|-------|
| `work_items` | `WorkItemModel` |
| `work_item_dependencies` | `WorkItemDependencyModel` |
| `agent_profiles` | `AgentProfileModel` |
| `work_actors` | `WorkActorModel` |
| `work_executions` | `WorkExecutionModel` |
| `work_reviews` | `WorkReviewModel` |
| `audit_entries` | `AuditEntryModel` |

Map the existing column names, keys, foreign keys, nullability, unique constraints, and check constraints.
Keep JSON payloads unchanged.
Preserve lowercase GUID text and round-trip timestamp text.
Use string columns or explicit conversions where provider defaults would change stored representations.
Configure aggregate version and payload concurrency checks.
Do not map domain aggregates as EF entities.

## Architecture

Introduce one internal persistence `DbContext`.
Register the model configurations through the context.
Keep the existing schema initializer as the only schema owner.
Do not call `EnsureCreated`, `EnsureDeleted`, or automatic EF migrations.
This avoids competing schema histories and preserves strict legacy validation.

Preserve empty-file initialization and upgrades from supported versions through version three.
Reject unknown versions, incomplete schemas, and invalid safety triggers without changing the database.
Keep database-level immutability and append-only triggers.

Share one context and transaction across aggregate writes and audit appends.
Flush writes when existing store behavior requires immediate visibility or immediate constraint failures.
Do not defer every write until the outer commit.
Clear tracking and transaction-local snapshots after commit or rollback.
Preserve loaded-instance provenance across supported retry paths.
Do not let EF tracking return stale rows during concurrency checks.

Preserve synchronous `Add` interfaces.
Use existing result types for expected errors.
Translate concurrency failures without changing their public error categories.
Do not broadly catch persistence exceptions.

Keep list filtering, counting, ordering, and paging inside SQLite.
Use mapped built-in JSON and date functions when LINQ needs existing payload fields.
Do not introduce handwritten SELECT expressions through `FromSql` or SQL execution APIs.
Preserve chronological ordering across timestamp offsets.
Preserve descending binary-text ID ordering for equal creation times.
Do not load all work items into memory to filter or page them.

## Execution and delegation

The coordinator prepares this plan and requests approval.
One fresh implementation agent owns the migration branch and worktree.
The agent implements the ordered tasks in `ef-core-todo.md`.
The coordinator does not edit production code.

Worktree: `/home/nixoninnes/Development/Cylon-ef-core-persistence`.
Branch: `refactor/ef-core-persistence`.
The previous cancelled planning agent owns no work in this worktree.

The implementer reports completed slices, focused test results, and blockers.
The implementer stops for unresolved behavior changes.
The coordinator arranges a fresh independent review of the completed diff.
The reviewer checks the original criteria and reports PASS or FAIL without changing code.
The implementer fixes reported defects before another fresh review.
The coordinator integrates changes only after PASS.
Preserve unrelated coordinator changes, including `AGENTS.md`.

## Completion criteria

1. Seven table models use the required namespace and colocated configurations.
2. All runtime infrastructure reads and writes use EF Core.
3. Only the approved schema-management SQL remains.
4. Existing files upgrade and reopen without data or payload changes.
5. Transaction, concurrency, immutability, hierarchy, and API behavior remain unchanged.
6. Tests prove server-side filtering and paging, including mixed timestamp offsets.
7. All existing tests and added regression tests pass without skipped tests or weaker assertions.
8. The solution builds without new warnings, and independent review reports PASS.
9. Related human documentation and knowledge reflect the new implementation.

## Risks

| Risk | Required protection |
|------|---------------------|
| EF tracking hides concurrent changes | Use fresh database reads and explicit concurrency tokens |
| Rollback leaves accepted tracked values | Clear tracking and transaction-local state |
| Deferred inserts change command behavior | Preserve write visibility and error timing |
| SQLite cannot order `DateTimeOffset` directly | Retain database-side chronological function semantics |
| JSON mapping changes payload shape | Keep current serializers and stored JSON |
| GUID conversion changes text casing | Preserve existing text representations explicitly |
| EF relationships change delete behavior | Match current foreign keys and delete restrictions |
| EF creates a second schema history | Retain the current initializer |
| Large shared changes cause conflicts | Use one sequential implementer and review each completed phase |

## Rollback

This migration must not change table layouts or stored payload formats.
Keep schema version three and existing triggers.
Verify that legacy-compatible fixtures remain readable after EF writes.
A code rollback must continue to read the same database file.
Do not use destructive down migrations or recreate user databases.

## References

- [SQLite provider limitations](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations)
- [EF concurrency](https://learn.microsoft.com/en-us/ef/core/saving/concurrency)
- [Existing task list](./ef-core-todo.md)
