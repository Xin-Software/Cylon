---
type: Playbook
title: Build and test
description: Commands to restore, build, and test the Cylon solution with the .NET 10 SDK.
tags: [playbook, build, testing, dotnet]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
verified: { by: process:dotnet-test, at: 2026-11-08T23:00:49Z }
sources:
  - id: slnx
    resource: ../../Cylon.slnx
    title: Solution file
---

# Prerequisites

* The .NET 10 SDK. Version 10.0.113 works.
* The SDK must support `.slnx` solution files and C# 14.

# Steps

Run all commands from the repository root.

1. Restore and build the solution:

   ```bash
   dotnet build Cylon.slnx
   ```

2. Run all tests:

   ```bash
   dotnet test Cylon.slnx
   ```

3. Run one test class:

   ```bash
   dotnet test Cylon.slnx --filter "FullyQualifiedName~WorkItemMutationTests"
   ```

4. Pack the CLI as a .NET tool:

   ```bash
   dotnet pack src/Cylon.Cli/Cylon.Cli.csproj -c Release -o ~/.nupkg
   ```

   The package contains the published API under `tools/net10.0/any/api/`.

# Expected result

On 2026-11-09, `dotnet test Cylon.slnx` passed 880 tests across all test projects.

# Related

* [Testing conventions](/conventions/testing-conventions.md)
* [Solution layout](/architecture/solution-layout.md)
