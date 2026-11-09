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

## Task 2: Bind and start the API

**Description:** Implement the approved API binding/control contract and detached start/discovery design.

**Acceptance criteria:**
- [x] Step 1 adds OS-assigned ephemeral IPv4 loopback binding and optional token-verified readiness and shutdown routes. Default direct API behavior and fixed-port behavior remain unchanged.
- [x] Step 2 starts one detached API per repository and OS user. Linked worktrees share its database and address. Start waits for token-verified health.
- [x] Step 2 stores the PID, process start time, address, and random control token under `.cylon/`. Concurrent starts publish one process's state atomically.
- [x] Step 2 reports an error instead of starting another API when a possibly live API fails health checks.
- [x] All steps preserve current API request protections. The control token does not authenticate work-item callers. Multi-user access and OS service management remain out of scope.

**Verification:** Test API binding, token-verified readiness and shutdown, and detached start with multiple worktrees and repositories.
Verify the work item API through the reported address.

**Verification evidence:**
- Focused CLI start tests — passed, 9 tests.
- `dotnet test tests/Cylon.Tests.Cli/Cylon.Tests.Cli.csproj` — passed, 22 tests.
- `dotnet test tests/Cylon.Tests.Api/Cylon.Tests.Api.csproj` — passed, 28 tests.
- `dotnet test Cylon.slnx` — passed, 769 tests.
- CLI integration tests launched real child APIs, verified health, and stopped them through token-protected graceful shutdown.
- Windows runtime tests were not available in the Linux environment.

**Dependencies:** Task 1.

## Task 3: Report and stop the API

**Description:** Implement `status` and `stop` against verified repository ownership.

**Acceptance criteria:**
- [ ] Status reports initialization, API state, and the address when running. It verifies process ownership.
- [ ] Stop affects the shared API without deleting the database. It requests graceful shutdown and never force-kills.
- [ ] Stop removes state only after the process exits or its start time changes.
- [ ] Stale records and unrelated processes cannot cause an unrelated process to be stopped.

**Verification:** Run process-level tests for running, stopped, stale, and unrelated-process cases.

**Dependencies:** Task 2.

## Task 4: Package and verify the workflow

**Description:** Provide a supported installation path and complete user documentation.

**Acceptance criteria:**
- [ ] The CLI and API are packaged as a .NET tool for Linux and Windows. The tool requires the .NET runtime.
- [ ] Users can run the CLI and its API outside the Cylon source checkout.
- [ ] Documentation states platform, installation, storage, backup, and security limits.
- [ ] A real multi-worktree workflow preserves data across API restarts.

**Verification:** Test installation and the documented workflow in a temporary repository.
Run the complete solution test suite.

**Dependencies:** Tasks 1–3. The distribution design is approved.
