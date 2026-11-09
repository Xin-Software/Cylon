# Repository-local use and CLI

## Status

The CLI currently implements `cylon init` only.
The CLI is not packaged as a standalone `cylon` command.
The `start`, `status`, and `stop` commands remain future work.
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

The examples below show the intended command names.
Only `init` is implemented, and standalone CLI packaging remains future work.
The CLI process commands and distribution are not implemented yet.
The API control routes are implemented when `Cylon:Api:ControlToken` is non-empty.

```sh
# From any worktree of the repository:
cylon init
cylon start
cylon status

# After agents finish their work:
cylon stop
```

`cylon init` resolves the main checkout from the current directory or linked worktree.
It creates or validates the repository's shared database.
Repeated initialization preserves existing work and audit history.
The command reports an incompatible or invalid database rather than replacing it.

`cylon start` is planned to start one detached API per repository and OS user against the shared database.
The API will use an OS-assigned ephemeral loopback port, and start will wait for token-verified health.
The API exposes token-verified health and graceful shutdown routes when configured.
Linked worktrees will discover the same address and database.
State under `.cylon/` will record the PID, process start time, address, and random control token.
If a possibly live API fails health checks, start will report an error and will not launch a second API.
The control token will manage lifecycle only. It will not authenticate work-item callers.

`cylon status` is planned to report whether the repository is initialized and whether its API is running.
When the API is running, it reports the address that clients should use.
Status will verify process ownership.

`cylon stop` is planned to stop the shared API for the repository.
Stopping it affects agents in every linked worktree.
It will request graceful shutdown and will never force-kill.
It will remove state only when the process is confirmed gone or its start time changed.
Stopping it must not delete the database.
When no API is running, the command should report that state.

The implemented `init` command identifies the repository through Git.
It rejects calls outside a Git working tree.
The API request protections remain unchanged.
The CLI and API will be distributed together as a .NET tool for Linux and Windows. The .NET runtime will be required.
Multi-user access and OS service management are out of scope.

## Current behavior

Today, the API can run directly with `dotnet run`.
Its configured database path is relative to the process working directory.
The current API does not discover a repository or coordinate linked worktrees.
Starting the API independently in different worktrees does not provide the intended shared workflow.

The CLI `init` command uses SQLite persistence to create new databases and upgrade supported schemas.
It does not start or coordinate an API process.
See [Local work item HTTP API](local-work-item-api.md) for the current run command and configuration.
