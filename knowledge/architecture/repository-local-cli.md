---
type: Architecture Pattern
title: Repository-local CLI
description: Current repository discovery and database initialization behavior in Cylon.Cli.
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
  - id: api-control-endpoints
    resource: ../../src/Cylon.Api/LocalApiControlEndpoints.cs
    title: Optional local API lifecycle endpoints
  - id: api-host
    resource: ../../src/Cylon.Api/Program.cs
    title: Local API host
---

# Implemented commands

`Cylon.Cli` implements `cylon init`, `cylon start`, `cylon status`, and `cylon stop`.
All four commands reject calls outside a Git working tree.
Git lists the worktrees, and the first listed path supplies the main checkout.
The CLI checks tracked `.cylon` paths in existing worktrees before initialization.

The database path is `.cylon/work-items.sqlite` in the main checkout.
The CLI resolves the main checkout's local `info/exclude` path through Git.
It preserves existing exclude rules and adds `/.cylon/`.
Git checks confirm that the database and SQLite sidecars are ignored.

`SqliteDatabaseInitializer` uses the infrastructure schema initializer.
The initializer preserves existing data and upgrades supported schema versions.
It rejects invalid or unsupported schemas without replacing the database.

`start` resolves the same database path from linked worktrees.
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

# Deferred commands and distribution

The CLI and API do not have .NET tool package metadata.
The CLI currently runs from build output with its API companion.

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
