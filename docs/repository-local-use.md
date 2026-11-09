# Repository-local use and CLI

## Status

This document describes the intended use of Cylon and a proposed CLI.
The CLI and shared repository discovery are not implemented.
The command examples describe the intended interface, not commands that work today.

## Repository scope

Cylon manages work for a Git repository.
One repository has one SQLite database and one running local API.
Agents in the main checkout and its linked worktrees use the same database through that API.
The API is local to the machine and uses loopback HTTP.

Linked worktrees share repository identity even when their working directories and branches differ.
Separate clones are separate local repositories, even when they have the same remote.
Sharing data between machines or separate clones is outside this design.

The database contains project work and audit history.
It will live in `.cylon/` in the main checkout.
The CLI will add `/.cylon/` to the repository's local Git exclude file.
Git must not track the database or its SQLite sidecar files.
Agents in linked worktrees must access the database through the API.
Removing the main checkout also removes the database.
The backup procedure remains an open decision.

The API has no caller authentication.
Other processes on the local machine can access it.
See [Local work item HTTP API](local-work-item-api.md) for the current security boundary.

## Intended workflow

The examples below are proposals.
They assume `cylon` is available on the command line.

```sh
# From any worktree of the repository:
cylon init
cylon start
cylon status

# After agents finish their work:
cylon stop
```

`cylon init` initializes the repository's shared database.
Running it again must preserve existing work and audit history.
It must report an incompatible or invalid database rather than replace it.

`cylon start` starts the repository's API against the shared database.
If that API is already running, the command should report its address.
Starting it from another linked worktree must not start a second repository API.

`cylon status` reports whether the repository is initialized and whether its API is running.
When the API is running, it reports the address that clients should use.

`cylon stop` stops the shared API for the repository.
Stopping it affects agents in every linked worktree.
Stopping it must not delete the database.
When no API is running, the command should report that state.

The CLI must identify the repository from the current worktree.
Outside a repository, it must report an error rather than use another repository's data.
It must distinguish a running Cylon API from an unrelated process before reporting or stopping it.
It must report startup failures and address conflicts clearly.

Different repositories need distinct local API addresses when their APIs run at the same time.
The port allocation and API discovery mechanisms remain open decisions.
Process ownership, stale process records, and concurrent start behavior also need a detailed design.

## Current behavior

Today, the API can run directly with `dotnet run`.
Its configured database path is relative to the process working directory.
The current API does not discover a repository or coordinate linked worktrees.
Starting the API independently in different worktrees does not provide the intended shared workflow.

The current SQLite persistence code initializes a new database and upgrades supported schemas when it opens the database.
This behavior does not provide the proposed `cylon init` command.
See [Local work item HTTP API](local-work-item-api.md) for the current run command and configuration.
