---
type: Architecture Pattern
title: Repository-local CLI
description: Current repository discovery, database initialization, and work listing behavior in Cylon.Cli.
tags: [architecture, cli, git, sqlite, local]
sources:
  - id: program
    resource: ../../src/Cylon.Cli/Program.cs
    title: CLI command entry point
  - id: initializer
    resource: ../../src/Cylon.Cli/RepositoryInitializer.cs
    title: Repository discovery and initialization
  - id: api-starter
    resource: ../../src/Cylon.Cli/ApiStarter.cs
    title: Detached API startup and state
  - id: api-process-lifetime
    resource: ../../src/Cylon.Api/ApiProcessLifetime.cs
    title: Detached API process session
  - id: sqlite-initializer
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteDatabaseInitializer.cs
    title: SQLite initialization entry point
  - id: database
    resource: ../../src/Cylon.Infrastructure/Persistence/SqliteDatabase.cs
    title: SQLite schema validation and upgrades
  - id: api-configuration
    resource: ../../src/Cylon.Api/LocalApiConfiguration.cs
    title: Local API listener configuration
  - id: repository-actor-configuration
    resource: ../../src/Cylon.Api/RepositoryLocalActorConfiguration.cs
    title: Repository-local browser actor selection
  - id: actor-selection-endpoint
    resource: ../../src/Cylon.Api/WorkActors/BrowserWorkActorSelectionEndpoint.cs
    title: Browser actor selection API
  - id: api-control-endpoints
    resource: ../../src/Cylon.Api/LocalApiControlEndpoints.cs
    title: Optional local API lifecycle endpoints
  - id: api-host
    resource: ../../src/Cylon.Api/Program.cs
    title: Local API host
  - id: work-item-lister
    resource: ../../src/Cylon.Cli/WorkItemLister.cs
    title: Work-item API listing and output
  - id: cli-project
    resource: ../../src/Cylon.Cli/Cylon.Cli.csproj
    title: CLI tool package and API companion targets
  - id: frontend-project
    resource: ../../src/Cylon.Frontend/Cylon.Frontend.csproj
    title: Frontend hosted-publish placeholder fix
  - id: user-guide
    resource: ../../docs/repository-local-use.md
    title: Repository-local use and installation
---

# Implemented commands

`Cylon.Cli` implements `cylon init`, `cylon start`, `cylon status`, `cylon stop`, and `cylon work list`.
Each command rejects calls outside a Git working tree.
Git lists the worktrees, and the first listed path supplies the main checkout.
The CLI checks tracked `.cylon` paths in existing worktrees before initialization.

The database path is `.cylon/work-items.sqlite` in the main checkout.
The repository configuration path is `.cylon/config.json` in the main checkout.
Linked worktrees share both paths through Git's main-checkout discovery.
The CLI resolves the main checkout's local `info/exclude` path through Git.
It preserves existing exclude rules and adds `/.cylon/`.
Git checks confirm that the database and SQLite sidecars are ignored.

`SqliteDatabaseInitializer` uses the infrastructure schema initializer.
The initializer preserves existing data and upgrades supported schema versions.
It rejects invalid or unsupported schemas without replacing the database.

`init` creates the reserved default Human through the application command pipeline.
It saves that Human as the browser actor when `config.json` has no selection.
Repeated initialization reuses that Human and preserves an existing browser selection.

`start` resolves the same database path from linked worktrees.
It passes the main checkout's repository configuration path to the API.
It initializes the database without provisioning the default Human.
It serializes starts with an exclusive `.cylon/api-start.lock` file.
It launches the API companion from the CLI output directory.
The API listens on an OS-assigned IPv4 loopback port.
The API writes its bound address to a unique startup file.
The CLI checks token-protected health before it reports success.
Pending state records the startup filename so a later start can recover a live API's published address.
The CLI keeps the startup file until it publishes and verifies the recovered state.
The Linux API process creates a new session before it binds.
The Windows API process starts without a console window.
The CLI stores PID, process start time, address, and random control token in `.cylon/api-state.json`.
The state file is published by a same-directory rename.
Linux state records use the process start-time tick from `/proc`.
Windows state records use the process start time from .NET.
The state file has owner-only read and write permissions on Linux.
The CLI reuses a live API only after token-protected health succeeds.
It removes stale state only after the process exits or its start time changes.
It retains state and refuses another API when a live process fails health.
The control token protects lifecycle routes only.
It does not authenticate work-item API callers.

The API reads `browserActorId` from `.cylon/config.json` during startup.
An explicit `Cylon:Api:BrowserActorId` configuration value takes precedence.
The unselected browser fallback ID is `11111111-1111-4111-8111-111111111111`.
It is reserved for non-human audit attribution.
It does not represent a provisioned Human or authenticate callers.
The API derives a missing repository config path from the configured database directory.
Standalone launches can set an absolute `Cylon:Api:RepositoryConfigPath`.
The API does not derive this path from its working directory.

`status` requires the shared database to exist and does not initialize it.
It serializes state reads and stale-state cleanup with the start lock.
It reports the API address only after process-start-time and token-health checks pass.
It removes stale state only after confirming process exit or a changed process start time.
It reports uncertain or unhealthy live state as an error and preserves that state.

`stop` requires the shared database and uses the same lock as `start` and `status`.
It verifies process start time and token-protected health before requesting shutdown.
It sends `POST /_cylon/shutdown` with the stored token and required mutation headers.
It waits up to five seconds and never force-kills a process.
It removes state only after confirming process exit or a changed process start time.
It preserves state when health, ownership, shutdown, or exit confirmation is uncertain.
It preserves the shared database when the API stops.

## Work item listing

`cylon work list` accepts no filter or one `--status <status>` filter.[^work-list]
The accepted status values are `backlog`, `ready`, `inProgress`, `blocked`, `awaitingReview`, `rejected`, `done`, and `cancelled`.
The CLI rejects unknown values, repeated filters, and other work-list arguments with usage and exit code 2.[^program]
The command obtains the running API address through `ApiStarter.Status`.
It does not start the API when the API is stopped.
It reads work items through paged `GET /api/work-items` requests, not direct database access.[^work-list]
Each request asks for 25 items, and the CLI follows the API's `totalPages` value.
The CLI adds the same status query filter to every page when the user supplies one.
It prints the `ID`, `TITLE`, and `STATUS` columns after all pages succeed.
It JSON-escapes titles so tabs and line breaks remain inside one row.
An empty result prints `No work items found.`.
A stopped API reports that users must run `cylon start` and returns exit code 1.
HTTP failures, transport errors, timeouts, and invalid API responses report an error and return exit code 1.[^program]

# Tool distribution

`Cylon.Cli` packs as the `Cylon.Cli` .NET tool with the `cylon` command.[^cli-project]
The package is framework-dependent and RID-agnostic under `tools/net10.0/any/`.
It requires the .NET 10 runtime with ASP.NET Core.
The `PublishApiCompanion` target runs after the CLI `Publish` target.
It publishes `Cylon.Api` into `api/` in the CLI publish folder without an apphost.
Tool packing globs the publish folder, so the package contains `tools/net10.0/any/api/`.
The published API contains `wwwroot` with `_framework`, so it does not need the source tree.
`ApiStarter` launches `api/Cylon.Api.dll` from `AppContext.BaseDirectory` with the API folder as the working directory.

API build output is not packed.
Its static web assets manifest points into the source tree.
`dotnet build` still copies the API build output to `$(OutDir)api` through `CopyApiCompanion`.
The CLI project reference to the API uses `Private="false"`.
This keeps API content files out of the CLI output root.

Hosted publish of `Cylon.Frontend` loads its build manifest in a separate project instance.[^frontend-project]
That instance does not have the source HTML list for placeholder replacement.
The frontend project captures source HTML assets after `ResolveProjectStaticWebAssets`.
It supplies them to the publish placeholder step when the SDK list is empty.
Without this, published `index.html` keeps `#[.{fingerprint}]` placeholders and the WebAssembly app does not start.

Linux installation and the multi-worktree workflow were verified on 2026-11-09.
Windows was not tested.

## Optional API control routes

When `Cylon:Api:ControlToken` is non-empty, the API exposes `GET /_cylon/health` and `POST /_cylon/shutdown`.
Both routes require one matching `X-Cylon-Control-Token` header.
Missing or incorrect tokens return 401.
The shutdown route also uses the existing mutation middleware.
It requires `X-Cylon-Client: agent` and a JSON content type.
It returns 202 and requests graceful host shutdown after the response completes.
Without a configured token, neither route is exposed.
The control token manages lifecycle only. It does not authenticate work-item callers.

Multi-user access and OS service management are out of scope.

[^cli-project]: CLI tool package and API companion targets
[^frontend-project]: Frontend hosted-publish placeholder fix
[^program]: CLI command parsing and error handling
[^work-list]: Work-item API pagination and terminal output
