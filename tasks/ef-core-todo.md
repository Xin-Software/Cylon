# EF Core migration tasks

See [the migration plan](./ef-core-plan.md) for decisions and completion criteria.
Run commands from the dedicated implementation worktree.
Keep implementation sequential because stores share context and transaction behavior.

## Task 1: Configure work item and audit table models

Dependencies: None.
Likely files: Three new model files under `src/Cylon.Infrastructure/Persistence/Models/`.

- [x] Map work items, dependency edges, and audit entries to their existing tables.
- [x] Colocate each configuration with its model in the required namespace.
- [x] Preserve text formats, composite keys, audit sequence generation, and concurrency tokens.

Verification: Build `src/Cylon.Infrastructure/Cylon.Infrastructure.csproj`.

## Task 2: Configure actor and execution table models

Dependencies: Task 1.
Likely files: Four new model files under `src/Cylon.Infrastructure/Persistence/Models/`.

- [x] Map profiles, actors, executions, and reviews to their existing tables.
- [x] Preserve foreign keys, unique execution links, attempt uniqueness, and check constraints.
- [x] Keep every configuration in its model file.

Verification: Build `src/Cylon.Infrastructure/Cylon.Infrastructure.csproj`.

## Task 3: Introduce the shared EF transaction boundary

Dependencies: Tasks 1 and 2.
Likely files: New context, transaction, unit of work, registration, and focused persistence tests.

- [x] Register one scoped context and preserve the existing public registration method.
- [x] Share its transaction with stores while preserving nested failure and cancellation behavior.
- [x] Clear tracking and transaction-local state without breaking rollback retries or gate waiters.

Verification:
`dotnet test tests/Cylon.Tests.Application/Cylon.Tests.Application.csproj --filter FullyQualifiedName~SqliteUnitOfWorkTests`.

## Checkpoint: Foundation

- [x] Build the solution.
- [x] Run persistence and schema migration tests.
- [x] Confirm that only the existing initializer owns schema creation and upgrades.

## Task 4: Migrate work item persistence

Dependencies: Task 3.
Likely files: Work item store, snapshot mapping, dependency model, and persistence tests.

- [x] Replace item reads, writes, hierarchy reads, and dependency updates with EF operations.
- [x] Preserve hierarchy validation, loaded-instance provenance, and version-plus-payload concurrency checks.
- [x] Preserve no-op saves, repeated saves, rollback retries, and immediate write visibility.

Verification:
`dotnet test tests/Cylon.Tests.Application/Cylon.Tests.Application.csproj --filter "FullyQualifiedName~SqliteUnitOfWorkTests|FullyQualifiedName~WorkItemConcurrencyTests"`.

## Task 5: Migrate the shared snapshot store

Dependencies: Task 4.
Likely files: Shared snapshot store, profile store, actor store, and focused tests.

- [x] Replace SQL table names and parameter hooks with typed persistence model operations.
- [x] Preserve actor validation, profile immutability, and snapshot hydration checks.
- [x] Preserve loaded-instance checks and the existing error categories.

Verification:
`dotnet test tests/Cylon.Tests.Application/Cylon.Tests.Application.csproj --filter "FullyQualifiedName~ExecutionCommandTests|FullyQualifiedName~SqliteUnitOfWorkTests"`.

## Task 6: Migrate execution and review persistence

Dependencies: Task 5.
Likely files: Execution store, review store, and execution, review, and recovery tests.

- [x] Replace attempt checks, completed-execution lookups, and recovery-child joins with EF queries.
- [x] Preserve execution completion rules, immutable reviews, and unique review links.
- [x] Commit execution, review, recovery, work item, and audit writes atomically.

Verification:
`dotnet test tests/Cylon.Tests.Application/Cylon.Tests.Application.csproj --filter "FullyQualifiedName~ExecutionCommandTests|FullyQualifiedName~ReviewCommandTests|FullyQualifiedName~RecoveryCommandTests"`.

## Checkpoint: Aggregate persistence

- [x] Run all application tests.
- [x] Reopen file-backed databases after writes and rollback paths.
- [x] Confirm that database triggers still reject prohibited mutations.

## Task 7: Migrate audit persistence

Dependencies: Task 6.
Likely files: Audit log, audit model, and auditing tests.

- [x] Replace audit inserts and reads with EF operations.
- [x] Preserve sequence ordering and exact event payloads.
- [x] Preserve active-transaction requirements and atomic rollback with aggregate writes.

Verification:
`dotnet test tests/Cylon.Tests.Application/Cylon.Tests.Application.csproj --filter "FullyQualifiedName~AuditEventHandlerTests|FullyQualifiedName~SqliteUnitOfWorkTests"`.

## Task 8: Migrate paged work item reads

Dependencies: Task 7.
Likely files: Work item reader, mapped database functions, query tests, and API tests.

- [x] Translate filters, totals, ordering, and pagination to database-side EF queries.
- [x] Preserve chronological ordering across offsets and descending binary ID ordering for ties.
- [x] Add regression coverage that proves EF sends filters and paging to SQLite.

Verification:
`dotnet test tests/Cylon.Tests.Application/Cylon.Tests.Application.csproj --filter FullyQualifiedName~WorkItemQueryTests`.
Run `dotnet test tests/Cylon.Tests.Api/Cylon.Tests.Api.csproj`.

## Task 9: Remove obsolete SQL access helpers

Dependencies: Task 8.
Likely files: Transaction helpers, schema initializer, persistence tests, and infrastructure project file if necessary.

- [x] Remove data-access command helpers that the migration made unused.
- [x] Confirm that remaining handwritten SQL serves only approved schema-management purposes.
- [x] Verify supported legacy upgrades, malformed-schema rejection, and database reopen behavior.

Verification:
`dotnet test tests/Cylon.Tests.Application/Cylon.Tests.Application.csproj --filter FullyQualifiedName~SqliteSchemaMigrationTests`.
Inspect infrastructure for command creation, SQL execution APIs, and handwritten SELECT, INSERT, UPDATE, or DELETE statements.
Keep intentional direct-SQL test fixtures that verify database protections.

## Task 10: Document and verify the completed migration

Dependencies: Task 9.
Likely files: Unit-of-work knowledge, package inventory, persistence documentation, and these task records.

- [x] Update affected knowledge and document the remaining schema-SQL exception.
- [x] Pass `dotnet test Cylon.slnx --no-restore` and `dotnet build Cylon.slnx --no-restore` without new warnings.
- [x] Record exact verification results and any remaining blockers.

## Checkpoint: Independent review and integration

Dependencies: Task 10.

- [x] A fresh reviewer checks the actual diff against the plan and reports PASS or FAIL.
- [x] The implementer fixes review defects and obtains a fresh PASS.
- [x] The coordinator integrates only reviewed changes and preserves unrelated local edits.
- [x] The coordinator removes the temporary implementation worktree after integration.

## Implementation verification

- `dotnet test Cylon.slnx --no-restore --verbosity minimal`: 674 passed, 0 failed, 0 skipped.
- `dotnet build Cylon.slnx --no-restore --verbosity minimal`: succeeded with 0 warnings and 0 errors.
- `WorkItemQueryTests`: 6 passed, including SQLite-side filter, count, sort, and paging assertions.
- The new paging regression covers mixed timestamp offsets and binary ID tie ordering.
- Schema migration and safety-trigger tests passed within all 148 application tests.
- EF Core packages remain at their existing centrally managed versions.
- Independent review passed after the legacy-payload and human-documentation corrections.

## Independent review correction

The first review found false concurrency failures when legacy payloads omitted optional execution metadata.
The store now retains exact loaded JSON in provenance and transaction-local saved snapshots.
Its EF compare-and-swap predicate uses that exact payload and the expected version.
Unchanged legacy saves do not rewrite stored JSON.
The regression covers mutation, repeated saves, rollback retry, and file-backed reopen.
Both regression cases failed before the correction.

- Focused legacy, concurrency, unit-of-work, and schema migration tests: 71 passed, 0 failed, 0 skipped.
- Full suite: 506 domain, 148 application, and 20 API tests passed.
- Solution build: 0 warnings and 0 errors.
- `git diff --check`: passed.
- A fresh independent review verified the correction.

## Human documentation correction

The fresh review passed the technical implementation and requested an update to the human persistence documentation.
`docs/work-item-auditing.md` now describes the scoped EF context, seven models, shared transaction, and schema-only SQL boundary.
This documentation-only correction does not change production code or require another test run.
The final independent review reported PASS.

## Integration verification

The coordinator integrated the reviewed migration into `main` at commit `4cae229`.
All 674 tests passed again after integration.
The solution build passed with zero warnings and errors.
The coordinator preserved unrelated local changes and removed the clean implementation worktree.
