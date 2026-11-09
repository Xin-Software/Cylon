---
type: Dependency Inventory
title: Package management
description: Central package versions for src and tests, and the technology stack they imply.
tags: [architecture, nuget, dependencies]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: src-props
    resource: ../../src/Directory.Packages.props
    title: src/Directory.Packages.props
  - id: tests-props
    resource: ../../tests/Directory.Packages.props
    title: tests/Directory.Packages.props
  - id: framework-csproj
    resource: ../../libs/Xin.Libs.Framework/Xin.Libs.Framework.csproj
    title: Xin.Libs.Framework project file
---

# Central package management

`src/Directory.Packages.props` enables central package management.[^src-props]
It sets `ManagePackageVersionsCentrally` and `CentralPackageTransitivePinningEnabled` to `true`.
Projects under `src/` and `tests/` must use `<PackageReference Include="..." />` without a `Version` attribute.

`tests/Directory.Packages.props` imports the `src` file and adds test packages.[^tests-props]

The `libs/` folder has no `Directory.Packages.props`.
Library projects set explicit `Version` attributes on each package reference.[^framework-csproj]

# Versions declared for src

| Package                                            | Version | Used now |
|----------------------------------------------------|---------|----------|
| `FluentValidation`                                 | 12.2.0  | Yes, by `Cylon.Domain` |
| `Microsoft.AspNetCore.Components.WebAssembly`      | 10.0.14 | No       |
| `Microsoft.AspNetCore.Components.WebAssembly.Server` | 10.0.14 | No     |
| `MudBlazor`                                        | 9.12.0  | No       |
| `Microsoft.AspNetCore.OpenApi`                     | 10.0.14 | No       |
| `Scalar.AspNetCore`                                | 2.18.7  | No       |
| `Microsoft.EntityFrameworkCore`                    | 10.0.14 | No       |
| `Microsoft.EntityFrameworkCore.Sqlite`             | 10.0.14 | No       |
| `Microsoft.EntityFrameworkCore.Design`             | 10.0.14 | No       |

# Versions declared for tests

| Package                      | Version | Used now |
|------------------------------|---------|----------|
| `xunit`                      | 2.9.3   | Yes      |
| `xunit.runner.visualstudio`  | 4.0.1   | Yes      |
| `Microsoft.NET.Test.Sdk`     | 18.11.0 | Yes      |
| `coverlet.collector`         | 10.1.0  | Yes      |
| `Aspire.Hosting.Testing`     | 13.6.1  | No       |
| `Microsoft.Playwright`       | 1.64.1  | No       |
| `MessagePack`                | 2.5.303 | No       |
| `MessagePack.Annotations`    | 2.5.303 | No       |
| `Testcontainers`             | 4.14.0  | No       |
| `Testcontainers.MsSql`       | 4.14.0  | No       |

# Implied stack (inferred)

The unused packages suggest a planned stack.
This is an inference, not a documented decision.

* A Blazor WebAssembly UI with MudBlazor components.
* An ASP.NET Core API with OpenAPI and the Scalar API reference UI.
* EF Core persistence with SQLite.
* Aspire orchestration, Playwright end-to-end tests, and SQL Server Testcontainers.

[^src-props]: src/Directory.Packages.props
[^tests-props]: tests/Directory.Packages.props
[^framework-csproj]: Xin.Libs.Framework project file
