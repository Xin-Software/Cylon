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

# Implemented command

`Cylon.Cli` implements `cylon init` only.
It rejects calls outside a Git working tree.
Git lists the worktrees, and the first listed path supplies the main checkout.
The CLI checks tracked `.cylon` paths in existing worktrees before initialization.

The database path is `.cylon/work-items.sqlite` in the main checkout.
The CLI resolves the main checkout's local `info/exclude` path through Git.
It preserves existing exclude rules and adds `/.cylon/`.
Git checks confirm that the database and SQLite sidecars are ignored.

`SqliteDatabaseInitializer` uses the infrastructure schema initializer.
The initializer preserves existing data and upgrades supported schema versions.
It rejects invalid or unsupported schemas without replacing the database.

# Deferred commands

`start`, `status`, and `stop` are not implemented.
The CLI does not manage API processes or provide package distribution.

## Optional API control routes

When `Cylon:Api:ControlToken` is non-empty, the API exposes `GET /_cylon/health` and `POST /_cylon/shutdown`.
Both routes require one matching `X-Cylon-Control-Token` header.
Missing or incorrect tokens return 401.
The shutdown route also uses the existing mutation middleware.
It requires `X-Cylon-Client: agent` and a JSON content type.
It returns 202 and requests graceful host shutdown after the response completes.
Without a configured token, neither route is exposed.
The control token manages lifecycle only. It does not authenticate work-item callers.

## Approved but not yet implemented

The approved design distributes the CLI and API together as a .NET tool for Linux and Windows. It requires the .NET runtime.
The CLI does not yet start or discover detached API processes.
One detached API will serve each repository and OS user, including its linked worktrees.
The OS will assign an ephemeral loopback port. Start will wait for token-verified health.
The `.cylon/` state records the PID, process start time, address, and random control token.
Status and stop verify ownership. Stop requests graceful shutdown and never force-kills.
State is removed only when the process is confirmed gone or its start time changed.
A possibly live API that fails health checks must block a second start.
Multi-user access and OS service management are out of scope.

Work proceeds in four reviewed slices.
They cover API binding and control, detached start and discovery, status and graceful stop, and tool distribution.
Verify tool use outside the source checkout.
