# Repository-local use and CLI

## Status

The CLI currently implements `cylon init`, `cylon start`, `cylon status`, and `cylon stop`.
The CLI is not packaged as a .NET tool.
The API exposes optional token-verified readiness and shutdown routes when configured.

## Repository scope

Cylon manages work for a Git repository.
One repository has one SQLite database and one running local API.
Agents in the main checkout and its linked worktrees use the same database through that API.
The API is local to the machine and uses loopback HTTP.

Linked worktrees share repository identity even when their working directories and branches differ.
Separate clones are separate local repositories, even when they have the same remote.
Sharing data between machines or separate clones is outside this design.

The database contains project work and audit history.
It lives in `.cylon/` in the main checkout.
The `init` command adds `/.cylon/` to the repository's local Git exclude file.
Git must not track the database or its SQLite sidecar files.
The `init` command checks that Git ignores the database and sidecars.
Agents in linked worktrees will access the database through the API.
Removing the main checkout also removes the database.
The backup procedure remains an open decision.

The API has no caller authentication.
Other processes on the local machine can access it.
The control token manages lifecycle only and does not authenticate work-item callers.
See [Local work item HTTP API](local-work-item-api.md) for the current security boundary.

## Command status

The CLI runs from build output and requires the .NET runtime.
The API companion runs beside the CLI build output.
The .NET tool package is not available yet.
The API control routes are implemented when `Cylon:Api:ControlToken` is non-empty.

```sh
# From any worktree of the repository:
cylon init
cylon start
cylon status
cylon stop
```

`cylon init` resolves the main checkout from the current directory or linked worktree.
It creates or validates the repository's shared database.
Repeated initialization preserves existing work and audit history.
The command reports an incompatible or invalid database rather than replacing it.

`cylon start` launches one detached API for the repository and current OS user.
It resolves the shared database from the main checkout.
Linked worktrees reuse the same database and API address.
The API binds an OS-assigned IPv4 loopback port.
The CLI discovers the address through a startup file.
It reports success only after token-protected health succeeds.
The Linux API process creates a new session before it binds.
The Windows API process starts without a console window.
The `.cylon/api-state.json` file records the PID, process start time, address, and random control token.
Pending state records the startup filename so a later start can recover a live API's published address.
An exclusive file lock serializes concurrent start commands.
The CLI reuses a live API only after token-protected health succeeds.
It removes stale state only after the process exits or its start time changes.
If a live API fails health checks, the CLI reports an error and does not start another API.
The control token manages lifecycle only. It does not authenticate work-item callers.

`cylon status` reports whether the repository is initialized and whether its API is running.
It reports the API address only after process identity and token-protected health checks pass.
If the repository is not initialized, the command reports an error without creating a database.
If the API is stopped, the command succeeds and reports that it is not running.
If a live process fails ownership or health checks, the command reports an error and preserves state.
The command removes stale state only after confirming process exit or a changed process start time.
It shares the start lock while it reads or cleans up API state.

`cylon stop` reports an error if the repository is not initialized.
If the API is already stopped, the command succeeds and preserves the database.
Before shutdown, the command verifies process identity and token-protected health.
It requests graceful shutdown through the token-protected API control route.
The request includes the required client and JSON headers.
The command waits up to five seconds and never force-kills a process.
It reports an error and preserves state if shutdown times out or ownership is uncertain.
It removes stale state only after confirming process exit or a changed process start time.
The command shares the start lock with `start` and `status`.

All implemented commands identify the repository through Git.
They reject calls outside a Git working tree.
The API request protections remain unchanged.
Multi-user access and OS service management are out of scope.

## Current behavior

Today, the API can run directly with `dotnet run`.
Its configured database path is relative to the process working directory.
The API does not discover a repository by itself.
The CLI coordinates API startup and linked worktrees.

The CLI `init` command uses SQLite persistence to create new databases and upgrade supported schemas.
The CLI `start` command launches the bundled API companion against that database.
See [Local work item HTTP API](local-work-item-api.md) for the current run command and configuration.
