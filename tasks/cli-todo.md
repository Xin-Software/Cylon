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
- [x] `status` reports initialization and API state. It reports the address only for a live process with matching start time and token-verified health.
- [x] `status` and `stop` report an error when the repository is not initialized.
- [x] `status` and `stop` succeed when the repository is initialized but the API is stopped. They preserve the database.
- [x] `status` and `stop` report an error and preserve state when a live process is unresponsive or ownership is uncertain.
- [x] `stop` verifies process identity and token health before requesting graceful shutdown. It never force-kills.
- [x] `stop` waits up to five seconds. It reports an error and preserves state if the process remains alive.
- [x] `status` removes stale state only after confirming process exit or a changed process start time.
- [x] `stop` removes stale state only after confirming process exit or a changed process start time.

**Implementation order:** Implement `status` first. Implement `stop` as the second slice.

**Task 3 verification evidence:**
- Status RED: Five process-level status tests failed before implementation (0 passed, 5 failed).
- Status GREEN: The focused status tests passed (5 tests).
- Stop RED: Eight process-level stop tests failed before implementation (0 passed, 8 failed).
- Stop GREEN: The focused stop tests passed (8 tests).
- `dotnet test tests/Cylon.Tests.Cli/Cylon.Tests.Cli.csproj` — passed, 35 tests.
- `dotnet test tests/Cylon.Tests.Api/Cylon.Tests.Api.csproj` — passed, 35 tests.
- `dotnet test Cylon.slnx` — passed, 792 tests: 539 Domain, 183 Application, 35 API, and 35 CLI.
- The stop timeout process-level test runs on Linux only.

The CLI and API still run from build output. .NET tool packaging remains Task 4 work.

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
