---
type: Repository Overview
title: Cylon overview
description: Purpose, maturity, and top-level layout of the Cylon .NET 10 repository.
tags: [overview, cylon, dotnet]
status: draft
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: slnx
    resource: ../Cylon.slnx
    title: Solution file
  - id: agents
    resource: ../AGENTS.md
    title: Agent instructions
  - id: actors
    resource: ../src/Cylon.Domain/WorkActors/AgentProfile.cs
    title: AgentProfile source
  - id: cli
    resource: ../src/Cylon.Cli/Program.cs
    title: Cylon CLI entry point
---

# Purpose

Cylon is a .NET 10 application in an early stage of development.
The domain models work items, the actors that do the work, and work executions.

The domain suggests a system that assigns work to AI agents and verifies the results.
This is an inference from the code, not a documented statement.
The evidence is as follows:

* [AgentProfile](/domain/work-actors.md) records an AI `Provider` and a `Model`.[^actors]
* [VerificationMethod](/domain/verification-criteria.md) includes `AgentReview`.
* [WorkItemKind](/domain/work-item.md) includes `Discovery`, `Design`, `Implementation`, and `Documentation`.

# Maturity

* `Cylon.Domain` contains work item, actor, and execution aggregates.
* `Cylon.Application` and `Cylon.Infrastructure` implement work item commands, queries, SQLite persistence, and audit logging.
* `Cylon.Api` exposes the local work item HTTP API.
* `Cylon.Cli` manages the repository-local API and lists work items.[^cli]
* `Cylon.Application.Contracts` defines public messages, responses, supporting DTOs, context, and independent enums.
* `docs/` contains the [work item auditing contract](../docs/work-item-auditing.md) and guides for the local API and CLI.
* `tests/` contains domain, application, API, and CLI test projects.

# Layout

| Folder   | Contents                                                              |
|----------|-----------------------------------------------------------------------|
| `libs/`  | Reusable libraries with the `Xin.Libs.*` namespace.                   |
| `src/`   | Cylon application projects and the CLI.                              |
| `tests/` | Test projects.                                                        |
| `docs/`  | Human documentation for work item audit events and the API.            |

Read [solution layout](/architecture/solution-layout.md) for the project graph.[^slnx]

# Key concepts

* [Result type](/results/result.md) - All operations return `Result<T>` instead of throwing.
* [Command pipeline](/framework/command-pipeline.md) - Commands flow through ordered middleware.
* [Aggregate state pattern](/domain/aggregate-state-pattern.md) - Aggregates hold validated, immutable state records.
* [Work item](/domain/work-item.md) - The main aggregate today.

[^slnx]: Solution file
[^actors]: AgentProfile source
[^cli]: Cylon CLI entry point
