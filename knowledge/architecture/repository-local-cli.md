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

## Approved but not yet implemented

The approved design distributes the CLI and API together as a .NET tool for Linux and Windows. It requires the .NET runtime.
One detached API serves each repository and OS user, including its linked worktrees.
The OS assigns an ephemeral loopback port. Start must wait for token-verified health.
The `.cylon/` state records the PID, process start time, address, and random control token.
Status and stop verify ownership. Stop requests graceful shutdown and never force-kills.
State is removed only when the process is confirmed gone or its start time changed.
A possibly live API that fails health checks must block a second start.
The token controls lifecycle only. It does not authenticate work-item callers.
Multi-user access and OS service management are out of scope.

The work proceeds in four reviewed slices: API binding and control contract; detached start and discovery; status and graceful stop; then tool distribution and outside-checkout verification.
