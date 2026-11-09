# Task list: Repository-local CLI

See [cli-plan.md](cli-plan.md) for the goal and constraints.

## Task 1: Initialize the repository database

**Description:** Add the first CLI slice with an `init` command.
Resolve the main checkout and initialize its shared SQLite database.
Protect `.cylon/` with the repository's local Git exclude file.

**Acceptance criteria:**
- [x] `init` works from the main checkout, a nested directory, and a linked worktree.
- [x] All linked worktrees resolve the same database; separate repositories do not.
- [x] Repeated initialization preserves existing data and rejects invalid schemas.
- [x] Git ignores the database and sidecars without changing tracked ignore files.
- [x] Initialization preserves existing exclude rules and reports tracked `.cylon` conflicts.
- [x] Calls outside a Git working tree and Git or database failures produce clear errors.
- [x] The user documentation distinguishes implemented and future commands.

**Verification evidence:**
- `dotnet test tests/Cylon.Tests.Cli/Cylon.Tests.Cli.csproj` — passed, 13 tests.
- `dotnet test Cylon.slnx` — passed: 539 Domain, 13 CLI, 20 API, and 180 Application tests.

**Dependencies:** None.

## Task 2: Start and discover the API

**Description:** Design and implement a repository-owned API process.

**Acceptance criteria:**
- [ ] Concurrent starts result in one ready API for each repository.
- [ ] Linked worktrees discover the same address and database.
- [ ] Different repositories can run simultaneously without address conflicts.
- [ ] Startup errors and stale state are reported without claiming success.

**Verification:** Run process-level tests with multiple worktrees and repositories.
Verify the work item API through the reported address.

**Dependencies:** Task 1 and the process ownership and distribution decisions.

## Task 3: Report and stop the API

**Description:** Implement `status` and `stop` against verified repository ownership.

**Acceptance criteria:**
- [ ] Status reports initialization, API state, and the address when running.
- [ ] Stop affects the shared API without deleting the database.
- [ ] Stale records and unrelated processes cannot cause an unrelated process to be stopped.

**Verification:** Run process-level tests for running, stopped, stale, and unrelated-process cases.

**Dependencies:** Task 2.

## Task 4: Package and verify the workflow

**Description:** Provide a supported installation path and complete user documentation.

**Acceptance criteria:**
- [ ] Users can run the CLI and its API outside the Cylon source checkout.
- [ ] Documentation states platform, installation, storage, backup, and security limits.
- [ ] A real multi-worktree workflow preserves data across API restarts.

**Verification:** Test installation and the documented workflow in a temporary repository.
Run the complete solution test suite.

**Dependencies:** Tasks 1–3 and the distribution decision.
