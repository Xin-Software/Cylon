# Implementation plan: Repository-local CLI

## Goal

Provide a CLI that manages one database and API for each local Git repository.
All linked worktrees use the same database and API.
Separate clones use separate data.

The CLI stores the database under `.cylon/` in the main checkout.
It adds `/.cylon/` to the repository's local Git exclude file.
Agents in linked worktrees access the database through the shared API.
Removing the main checkout also removes the data.
Backups and data sharing between clones are outside this plan.

## Current state

The API uses a configured SQLite path and listens on loopback.
Its persistence layer creates and upgrades supported SQLite schemas when it opens a database.
The API does not discover repositories or coordinate processes.
The current API startup remains available while the CLI is developed.

## Implementation stages

1. **API binding and control contract:** Add dynamic IPv4 loopback binding and token-verified readiness and lifecycle control. Preserve the existing default and fixed-port behavior.
2. **Detached start and discovery:** Launch one API per repository and OS user. Share it across linked worktrees. Wait for token-verified health, and publish state atomically under `.cylon/`.
3. **Status and graceful stop:** Add `status` and `stop` as separate tested slices. Verify process ownership using the PID and process start time. Report uncertain state without clearing it. Request graceful shutdown without force-killing. Wait up to five seconds, and remove state only when the process is confirmed gone or its start time changed.
4. **Tool distribution:** Package the CLI and API together as a .NET tool for Linux and Windows. Require the .NET runtime and verify the workflow outside the source checkout.

Each slice requires focused tests, independent review, and integration.
The detailed tasks and their acceptance criteria are in [cli-todo.md](cli-todo.md).

## Design constraints

- Resolve the main checkout and local exclude file through Git rather than parsing `.git` files.
- Reject commands outside a Git working tree.
- Refuse to treat tracked `.cylon` files as ignored or overwrite them.
- Preserve existing local Git exclude rules.
- Never replace an existing incompatible or invalid database.
- Preserve the current schema initialization and upgrade rules.
- Use loopback HTTP and retain the existing API request protections.
- Do not identify an API solely by a PID or an occupied port.
- Handle simultaneous starts without creating two APIs for one repository.
- Do not stop a process unless its repository ownership is verified.
- Surface startup, permission, Git, schema, and process errors to the caller.

## Approved design

- Distribute the CLI and API together as a .NET tool for Linux and Windows. Require the .NET runtime.
- Run one detached API per repository and OS user. Linked worktrees share that API.
- Let the operating system assign an ephemeral loopback port. The start command waits for token-verified health.
- Store the PID, process start time, address, and random control token under `.cylon/`.
- Verify ownership for status and stop. Request graceful shutdown, and never force-kill.
- Remove state only after confirming the process is gone or its start time changed.
- If a possibly live process fails health checks, report an error and do not start a second API.
- Preserve current API request protections. The control token manages lifecycle only; it does not authenticate work-item callers.
- Multi-user access and OS service management are out of scope.

The API binding and detached `start` slices are implemented.
The `status` behavior is implemented. The `stop` and .NET tool distribution slices remain future work.
See [cli-todo.md](cli-todo.md) for verified acceptance criteria.

### Approved Task 3 behavior

- `status` reports whether the repository is initialized, whether its API is running, and the address when healthy.
- `status` and `stop` report an error when the repository is not initialized.
- An initialized repository with no running API is a successful status result.
- A live process that fails health or ownership checks produces an error. The command keeps uncertain state.
- `stop` succeeds when no API is running.
- For a verified API, `stop` requests token-protected graceful shutdown and waits up to five seconds.
- If the process remains alive after five seconds, `stop` reports an error and keeps state.
- Commands never force-kill a process or stop a process with unverified ownership.
- Commands preserve the database and current API request protections.
- Multi-user access, service management, restarts, force-kill, and .NET tool packaging are outside Task 3.

Implement `status` first, then implement `stop` against the same ownership checks.
Each slice requires focused process-level tests, independent review, and integration.

## Verification

Use temporary Git repositories and linked worktrees for integration tests.
Use temporary database paths so tests do not alter project data.
Run focused tests for each stage and the solution tests before integration.
Verify the intended workflow with real CLI processes and a loopback API.
