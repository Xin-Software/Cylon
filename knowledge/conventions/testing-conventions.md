---
type: Guideline
title: Testing conventions
description: xUnit test structure, naming, data sources, and assertion helpers in Cylon.Tests.Domain.
resource: ../../tests/Cylon.Tests.Domain/
tags: [conventions, testing, xunit]
generated: { by: copilot-sdk/assistant, at: 2026-11-09T00:08:36Z }
verified: { by: process:dotnet-test, at: 2026-11-09T00:08:36Z }
sources:
  - id: tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemMutationTests.cs
    title: WorkItemMutationTests.cs
  - id: lifecycle-tests
    resource: ../../tests/Cylon.Tests.Domain/WorkItems/WorkItemLifecycleTests.cs
    title: WorkItemLifecycleTests.cs
  - id: csproj
    resource: ../../tests/Cylon.Tests.Domain/Cylon.Tests.Domain.csproj
    title: Cylon.Tests.Domain.csproj
---

# Framework

* Use xUnit 2.9.3. The project adds a global `using Xunit;`.[^csproj]
* `coverlet.collector` collects coverage.
* Test folders mirror the domain folders, for example `WorkItems/`.

# Naming

Use the form `Subject_Condition_ExpectedResult`.[^tests]
Examples:

* `Create_WithValidValues_ReturnsWorkItemAndCreatedEvent`
* `SetTitle_WithInvalidValue_PreservesStateAndReturnsNoEvents`
* `SuccessfulCommits_IncreaseVersionOnlyOncePerInstance`

# Data

* Use `[Theory]` with `[InlineData]` for small input sets.
* Use `[MemberData]` with a static `TheoryData<...>` method for generated sets.
* `StatusTransitions()` generates every pair of statuses for the internal transition helper.
  Public intent operations have separate lifecycle tests.
* Use fixed GUIDs, for example `00000000-0000-0000-0000-000000000001`, for determinism.
* Pass an explicit `MutationContext` to each work item mutation test.
* Cast out-of-range integers to enums to test invalid values, for example `(WorkItemKind)100`.

# Helpers

| Helper                     | Purpose                                                       |
|----------------------------|---------------------------------------------------------------|
| `NewItem(...)`             | Builds a valid `WorkItem` with defaults. Each argument overrides one field. |
| `AssertSuccessfulMutation` | Asserts success, the same instance, one rich work item event, and the expected state. |
| `AssertFailedMutation`     | Asserts a `ValidationError`, no item, no events, and an unchanged state. Returns the error. |
| `AssertState`              | Compares all public properties of two work items.             |

# Run

See [build and test](/playbooks/build-and-test.md).

[^tests]: WorkItemMutationTests.cs
[^csproj]: Cylon.Tests.Domain.csproj
