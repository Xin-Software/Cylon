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
Process ownership, readiness, port selection, and distribution need decisions first.
