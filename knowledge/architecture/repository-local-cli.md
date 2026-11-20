---
type: Architecture Pattern
title: Repository-local CLI
description: Repository discovery, database initialization, API lifecycle, and work item listing in Cylon.Cli.
tags: [architecture, cli, git, sqlite, local]
sources:
  - id: program
    resource: ../../src/Cylon.Cli/Program.cs
    title: CLI command entry point
  - id: initializer
    resource: ../../src/Cylon.Cli/RepositoryInitializer.cs
    title: Repository discovery and initialization
  - id: skill-installer
    resource: ../../src/Cylon.Cli/SkillInstaller.cs
    title: Portable skill installation
  - id: work-list
    resource: ../../src/Cylon.Cli/WorkItemLister.cs
    title: Read-only work item listing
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
  - id: api-control-endpoints
    resource: ../../src/Cylon.Api/LocalApiControlEndpoints.cs
    title: Optional local API lifecycle endpoints
  - id: api-host
    resource: ../../src/Cylon.Api/Program.cs
    title: Local API host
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

`Cylon.Cli` implements `init`, `start`, `status`, `stop`, and `work list`.
These commands require a Git working tree.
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

`init` creates or validates the shared database without creating or selecting actors.
Repeated initialization preserves existing actors, audit history, and repository configuration.
`init` copies the bundled portable skills to `.agents/skills/cylon/` in the current directory.
`init --with-extra-skills` also copies the engineering and productivity bundles under `.agents/skills/`.
It adds missing files and preserves existing files.
The skill installer rejects links in destination directory paths below the current directory.

`start` resolves the same database path from linked worktrees.
It does not read or pass the legacy repository configuration to the API.
It initializes the database and starts the API without provisioning or selecting actors.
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

The API does not receive repository actor-selection configuration.
The CLI preserves legacy configuration files without reading or changing their contents.
Business writes use caller-supplied attribution without configured actor IDs or profiles.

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

`work list` requires a running repository API.[^work-list]
It reads every page from the work item list endpoint.
Use `--status` to filter by a camel-case work item status.
The command prints an ID, title, and status for each item.

# Tool distribution

`Cylon.Cli` packs as the `Cylon.Cli` .NET tool with the `cylon` command.[^cli-project]
The package is framework-dependent and RID-agnostic under `tools/net10.0/any/`.
It requires the .NET 10 runtime with ASP.NET Core.
The CLI project copies the Cylon, engineering, and productivity skill bundles to `skills/` in build and publish outputs.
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
It requires a JSON content type and the matching control token.
It returns 202 and requests graceful host shutdown after the response completes.
Without a configured token, neither route is exposed.
The control token manages lifecycle only. It does not authenticate work-item callers.

Multi-user access and OS service management are out of scope.

[^cli-project]: CLI tool package and API companion targets
[^frontend-project]: Frontend hosted-publish placeholder fix
[^work-list]: Read-only work item listing
