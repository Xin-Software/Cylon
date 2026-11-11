# Repository-local use and CLI

## Status

The CLI implements `cylon init`, `cylon start`, `cylon status`, `cylon stop`, and `cylon work list`.
The `Cylon.Cli` .NET tool package contains the CLI and the published API with its frontend.
The API exposes optional token-verified readiness and shutdown routes when configured.

## Requirements and platforms

The tool requires the .NET 10 runtime with the ASP.NET Core shared framework.
The package is framework-dependent and does not contain a runtime.
The package does not target one runtime identifier.
Git must be available on the `PATH`.

The tool supports Linux and Windows.
The Linux workflow was tested on 2026-11-09.
The Windows workflow is not tested yet.

## Installation

The package is not published to a public feed.
Build the package from the repository root:

```sh
dotnet pack src/Cylon.Cli/Cylon.Cli.csproj -c Release -o ~/.nupkg
```

The `scripts/repack.sh` script runs the same pack command and copies the package to `~/.nupkg`.

Register the package folder as a NuGet source one time if it is not registered:

```sh
dotnet nuget add source ~/.nupkg --name local-nupkg
```

Install the tool for the current user:

```sh
dotnet tool install --global Cylon.Cli --version 0.1.0 --add-source ~/.nupkg
```

The tool command is `cylon`.
To install a rebuilt package with the same version, uninstall the tool first.
Then remove the `cylon.cli` folder from the NuGet global packages folder, and install again.
The global packages folder is `~/.nuget/packages` by default.

```sh
dotnet tool uninstall --global Cylon.Cli
```

The tool runs outside the Cylon source checkout.
The package contains the API in the `api/` folder beside the CLI.
The API serves the frontend from its published `wwwroot` folder.

## Storage and backup

The database is `.cylon/work-items.sqlite` in the main checkout.
Linked worktrees use the database of their main checkout.
The `.cylon/` folder also contains `config.json`, API state, and the start lock.

The `config.json` file stores the browser actor selection.
`cylon init` selects the default Human when no selection exists.
The CLI points the API to this file in the main checkout.
Linked worktrees share the same selection.
The file is not a secret and remains local to the repository.

To make a backup, stop the API first:

```sh
cylon stop
```

Then copy `.cylon/work-items.sqlite` to a location outside the main checkout.
Do not copy the database while the API runs.
To restore a backup, stop the API and replace `.cylon/work-items.sqlite` with the copy.

Removing the main checkout also removes the database.
Make a backup before you remove or reclone the main checkout.

## Security limits

The API listens only on the IPv4 loopback address.
The API has no caller authentication.
All processes on the local machine can send requests to the API.
The random control token protects only the health and shutdown routes.
It does not authenticate work-item callers.
Each API serves one repository for one OS user.
Multi-user access and OS service management are out of scope.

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
Agents in linked worktrees access the database through the API.
Removing the main checkout also removes the database.
See [Storage and backup](#storage-and-backup) for the backup procedure.

The API has no caller authentication.
Other processes on the local machine can access it.
The control token manages lifecycle only and does not authenticate work-item callers.
See [Local work item HTTP API](local-work-item-api.md) for the current security boundary.

## Command status

The installed tool starts the API from the `api/` folder in the tool package.
A CLI build from source copies the API build output to the `api/` folder beside the CLI.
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
Initialization also creates the default Human actor when it does not exist.
Starting the API does not create or select an actor.

`cylon start` launches one detached API for the repository and current OS user.
It resolves the shared database from the main checkout.
It also passes the main checkout's `.cylon/config.json` path to the API.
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

## Work item listing

Use `cylon work list` to list repository work items.
Use `cylon work list --status ready` to list items with one status.
The command accepts one `--status <status>` filter.
Supported values are `backlog`, `ready`, `inProgress`, `blocked`, `awaitingReview`, `rejected`, `done`, and `cancelled`.
The command discovers the API through the same repository lifecycle state as `cylon status`.
It reads work items only through `GET /api/work-items`.
It does not read work items directly from SQLite or start the API.
Run `cylon start` before listing when the API is stopped.
The command requests 25 items per page and follows every reported page.
It prints output only after every page succeeds.
The output uses tab-separated `ID`, `TITLE`, and `STATUS` columns.
Each item uses one row, and JSON escaping keeps title control characters inside that row.
The command prints `No work items found.` when no items match.
Invalid arguments print usage and the supported statuses, then return exit code 2.
An API that is stopped, unavailable, or returns an error causes exit code 1.
Malformed API responses and request timeouts also cause exit code 1.

## Browser actor selection

`cylon init` selects the default Human for browser requests.
The API loads that selection when it starts.
Use `GET /api/work-actors/browser` to inspect the saved selection and effective actor.
Use `PUT /api/work-actors/browser` with `{"actorId":"<guid>"}` to select an actor.
The API accepts only an existing, active Human actor.
Browser mutations require `X-Cylon-Client: browser` and a same-origin `Origin` header.
The client label provides audit attribution and does not authenticate the caller.
The API saves the selection to `.cylon/config.json`.
Repeated `cylon init` calls preserve the saved selection.
The running API keeps its current actor until restart.
The response reports `restartRequired` when the saved and effective actors differ.
Stop and start the API to apply a saved selection.

An explicit `Cylon:Api:BrowserActorId` configuration value overrides the saved selection.
The API uses the saved selection when this override is absent.
When no selection exists, the fallback ID is `11111111-1111-4111-8111-111111111111`.
It is reserved for non-human audit attribution and is not a provisioned actor.
It does not authenticate callers or authorize requests.
Standalone API launches can set `Cylon:Api:RepositoryConfigPath` to an absolute path.
Otherwise, the API derives `config.json` from its configured database directory.
The API does not derive this path from its working directory.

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
