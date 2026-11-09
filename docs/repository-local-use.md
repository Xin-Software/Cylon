# Repository-local use and CLI

## Status

The CLI currently implements `cylon init` only.
The CLI is not packaged as a standalone `cylon` command.
The `start`, `status`, and `stop` examples describe planned commands.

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
See [Local work item HTTP API](local-work-item-api.md) for the current security boundary.

## Command status

The examples below show the intended command names.
Only `init` is implemented, and standalone CLI packaging remains future work.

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

`cylon start` is planned to start the repository's API against the shared database.
If that API is already running, the command should report its address.
Starting it from another linked worktree must not start a second repository API.

`cylon status` is planned to report whether the repository is initialized and whether its API is running.
When the API is running, it reports the address that clients should use.

`cylon stop` is planned to stop the shared API for the repository.
Stopping it affects agents in every linked worktree.
Stopping it must not delete the database.
When no API is running, the command should report that state.

The implemented `init` command identifies the repository through Git.
It rejects calls outside a Git working tree.
Future process commands must distinguish a Cylon API from unrelated processes.
They must report startup failures and address conflicts clearly.

Different repositories need distinct local API addresses when their APIs run at the same time.
The port allocation and API discovery mechanisms remain open decisions.
Process ownership, stale process records, and concurrent start behavior also need a detailed design.

## Current behavior

Today, the API can run directly with `dotnet run`.
Its configured database path is relative to the process working directory.
The current API does not discover a repository or coordinate linked worktrees.
Starting the API independently in different worktrees does not provide the intended shared workflow.

The CLI `init` command uses SQLite persistence to create new databases and upgrade supported schemas.
It does not start or coordinate an API process.
See [Local work item HTTP API](local-work-item-api.md) for the current run command and configuration.
