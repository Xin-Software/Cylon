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

**Description:** Implement the approved API binding and detached start/discovery design.

**Acceptance criteria:**
- [ ] Step 1 adds OS-assigned ephemeral IPv4 loopback binding and token-verified readiness/control. Default direct API behavior and fixed-port behavior remain unchanged.
- [ ] Step 2 starts one detached API per repository and OS user. Linked worktrees share its database and address. Start waits for token-verified health.
- [ ] Step 2 stores the PID, process start time, address, and random control token under `.cylon/`. Concurrent starts publish one process's state atomically.
- [ ] Step 2 reports an error instead of starting another API when a possibly live API fails health checks.
- [ ] Step 3 makes status and stop verify process ownership. Stop requests graceful shutdown, never force-kills, and removes state only after the process is gone or its start time changed.
- [ ] Step 4 packages the CLI and API as a .NET tool for Linux and Windows. The tool requires the .NET runtime and works outside the source checkout.
- [ ] All steps preserve current API request protections. The control token does not authenticate work-item callers. Multi-user access and OS service management remain out of scope.

**Verification:** Test process ownership, readiness, state publication, status, and graceful stop with multiple worktrees and repositories.
Verify the work item API through the reported address and test installation outside the source checkout on Linux and Windows.

**Dependencies:** Task 1.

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

**Dependencies:** Tasks 1–3. The distribution design is approved.
