---
type: Solution Structure
title: Solution layout
description: Projects, layers, and project references in Cylon.slnx.
resource: ../../Cylon.slnx
tags: [architecture, projects, layering]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
verified: { by: process:dotnet-test, at: 2026-11-08T23:00:49Z }
sources:
  - id: slnx
    resource: ../../Cylon.slnx
    title: Solution file
  - id: domain-csproj
    resource: ../../src/Cylon.Domain/Cylon.Domain.csproj
    title: Cylon.Domain project file
  - id: framework-csproj
    resource: ../../libs/Xin.Libs.Framework/Xin.Libs.Framework.csproj
    title: Xin.Libs.Framework project file
  - id: infrastructure-csproj
    resource: ../../src/Cylon.Infrastructure/Cylon.Infrastructure.csproj
    title: Cylon.Infrastructure project file
  - id: api-csproj
    resource: ../../src/Cylon.Api/Cylon.Api.csproj
    title: Cylon.Api project file
  - id: frontend-csproj
    resource: ../../src/Cylon.Frontend/Cylon.Frontend.csproj
    title: Cylon.Frontend project file
  - id: cli-csproj
    resource: ../../src/Cylon.Cli/Cylon.Cli.csproj
    title: Cylon.Cli project file
  - id: api-tests-csproj
    resource: ../../tests/Cylon.Tests.Api/Cylon.Tests.Api.csproj
    title: Cylon.Tests.Api project file
  - id: cli-tests-csproj
    resource: ../../tests/Cylon.Tests.Cli/Cylon.Tests.Cli.csproj
    title: Cylon.Tests.Cli project file
---

# Projects

The solution uses the `.slnx` format.[^slnx]
All projects target `net10.0` with `ImplicitUsings` and `Nullable` enabled.

| Project                        | Folder   | State        | Purpose                                                   |
|--------------------------------|----------|--------------|-----------------------------------------------------------|
| `Xin.Libs.Results`             | `libs/`  | Implemented  | [Result, Error, Decision, and Unit types](/results/index.md). |
| `Xin.Libs.Framework`           | `libs/`  | Implemented  | [CQRS buses, middleware, events, unit of work](/framework/index.md). |
| `Cylon.Domain`                 | `src/`   | Partial      | [Domain aggregates](/domain/index.md).                    |
| `Cylon.Application`           | `src/`   | Implemented  | Work item and plan handlers, plus audit contracts.       |
| `Cylon.Application.Contracts`  | `src/`   | Implemented  | Public messages, responses, DTOs, context, and independent enums. |
| `Cylon.Infrastructure`        | `src/`   | Implemented  | EF Core persistence over the versioned SQLite schema, including plan snapshots. |
| `Cylon.Api`                   | `src/`   | Implemented  | Loopback-only work item and plan HTTP endpoints with OpenAPI. |
| `Cylon.Frontend`              | `src/`   | Implemented  | Blazor WebAssembly interface served by `Cylon.Api`.      |
| `Cylon.Cli`                    | `src/`   | Implemented  | Repository-local `init` command.                          |
| `Cylon.Tests.Domain`           | `tests/` | Implemented  | xUnit tests for work item mutations.                      |
| `Cylon.Tests.Application`      | `tests/` | Implemented  | xUnit application and SQLite persistence integration tests. |
| `Cylon.Tests.Api`              | `tests/` | Implemented  | File-backed HTTP integration tests for the local API.     |
| `Cylon.Tests.Cli`              | `tests/` | Implemented  | Git repository and SQLite integration tests for `init`.  |

# Project references

```
Cylon.Tests.Application ──► Cylon.Application ──► Cylon.Domain ──► Xin.Libs.Framework ──► Xin.Libs.Results
          ├─────────────────────────────────────► Cylon.Domain
          └─────────────────────────────────────► Cylon.Infrastructure ──► Cylon.Application
                                                           ├──────────────► Cylon.Domain
                                                           └──────────────► Xin.Libs.Framework
Cylon.Tests.Domain ───────────────────────────────────────► Cylon.Domain
Cylon.Application ──► Cylon.Application.Contracts ──► Xin.Libs.Framework
Cylon.Api ──► Cylon.Application, Cylon.Domain, Cylon.Infrastructure, Xin.Libs.Framework
Cylon.Api ──► Cylon.Frontend (static web assets and WebAssembly host)
Cylon.Frontend ──► Cylon.Application.Contracts
Cylon.Tests.Api ──► Cylon.Api
Cylon.Tests.Frontend ──► Cylon.Frontend
Cylon.Cli ──► Cylon.Infrastructure ──► Cylon.Application, Cylon.Domain, Xin.Libs.Framework
Cylon.Tests.Cli ──► Cylon.Cli
```

* `Cylon.Domain` references both libraries and the `FluentValidation` package.[^domain-csproj]
* `Xin.Libs.Framework` references `Xin.Libs.Results`.[^framework-csproj]
* `Xin.Libs.Framework` also references `Microsoft.Extensions.DependencyInjection.Abstractions` and `Microsoft.Extensions.Logging.Abstractions` version 10.0.14.
* `Cylon.Application` references `Cylon.Application.Contracts`, `Cylon.Domain`, and `Xin.Libs.Framework`.
* `Cylon.Application.Contracts` references only `Xin.Libs.Framework`.
* Contracts have no direct or transitive dependency on Domain, Application, or Infrastructure.
* `Cylon.Infrastructure` references `Cylon.Application`, `Cylon.Domain`, and `Xin.Libs.Framework`.
* `Cylon.Tests.Application` references the application, domain, and infrastructure projects.
* The application tests reference `Microsoft.Extensions.DependencyInjection` to run the real framework command bus and middleware.
* `Cylon.Api` registers application handlers, SQLite persistence, and explicit work item endpoints.
* `Cylon.Api` serves the `Cylon.Frontend` WebAssembly assets and routes client paths to its shell.
* `Cylon.Frontend` uses public contract read models and calls its same-origin API.
* `Cylon.Tests.Api` uses `WebApplicationFactory` and isolated SQLite database files.
* `Cylon.Tests.Frontend` verifies typed API paging, problem details, and mutation preconditions.
* `Cylon.Cli` references `Cylon.Infrastructure` for versioned SQLite database initialization.
* `Cylon.Tests.Cli` uses temporary Git repositories and linked worktrees.

# Work item boundary

`src/Cylon.Application.Contracts/WorkItems/WorkItemContracts.cs` defines messages and DTOs in `Cylon.Application.Contracts.WorkItems`.
Import that namespace instead of `Cylon.Application.WorkItems` for commands, queries, and read models.
Commands accept GUID identities and return `WorkItemIdResponse` or `WorkItemIdsResponse`.
`src/Cylon.Application.Contracts/MutationContext.cs` defines `Cylon.Application.Contracts.MutationContext`.
`src/Cylon.Application/ContractMappings.cs` converts boundary values into domain values without replacing domain validation.
It also projects domain items into contract read models for both get and list queries.
Application retains handlers and internal persistence ports under `src/Cylon.Application/WorkItems/`.
Infrastructure retains domain IDs and enums in its serialized SQLite payloads.

# Global usings

`Cylon.Domain/GlobalUsings.cs` imports `Xin.Libs.Framework` and `Xin.Libs.Results` globally.
Domain files do not need to import these namespaces.

[^slnx]: Solution file
[^domain-csproj]: Cylon.Domain project file
[^framework-csproj]: Xin.Libs.Framework project file
[^api-csproj]: Cylon.Api project file
[^frontend-csproj]: Cylon.Frontend project file
[^api-tests-csproj]: Cylon.Tests.Api project file
[^cli-csproj]: Cylon.Cli project file
[^cli-tests-csproj]: Cylon.Tests.Cli project file
