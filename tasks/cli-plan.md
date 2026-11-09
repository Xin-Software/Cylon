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

1. **Initialize:** Discover the main checkout and initialize its SQLite database.
   Verify repeated initialization preserves data and linked worktrees resolve the same database.
2. **Start and discover:** Launch one API for a repository and report its address.
   Verify concurrent starts, multiple repositories, readiness, failures, and worktree access.
3. **Status and stop:** Report repository and API state and safely stop the owned API.
   Verify stale records, unrelated processes, repeated stops, and preserved data.
4. **Distribution and documentation:** Make the CLI and API available outside the Cylon source checkout.
   Verify installation, upgrades, supported platforms, and the complete workflow.

The detailed tasks and their acceptance criteria are in [cli-todo.md](cli-todo.md).
Each stage requires focused tests and a review before integration.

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

## Decisions needed before later stages

- Choose how the CLI installs or locates an API executable outside the Cylon checkout.
- Define process ownership, readiness, port selection, and stale-record recovery.
- Define supported operating systems and shutdown behavior.
- Decide how existing databases from direct API use can be adopted without data loss.

Do not implement process management until these decisions have a testable design.

## Verification

Use temporary Git repositories and linked worktrees for integration tests.
Use temporary database paths so tests do not alter project data.
Run focused tests for each stage and the solution tests before integration.
Verify the intended workflow with real CLI processes and a loopback API.
