---
type: Guideline
title: Coding conventions
description: C# style and design rules observed across the libs and domain projects.
tags: [conventions, csharp, style]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: workitem
    resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
    title: WorkItem.cs
  - id: bus
    resource: ../../libs/Xin.Libs.Framework/ICommandBus.cs
    title: ICommandBus.cs
  - id: errext
    resource: ../../libs/Xin.Libs.Results/ErrorExtensions.cs
    title: ErrorExtensions.cs
---

# Language and project settings

* Target `net10.0`. Enable `ImplicitUsings` and `Nullable` in every project.
* Use file-scoped namespaces.
* Use C# 14 `extension(...)` blocks for new extension members.[^errext]
* Use collection expressions, for example `Event[] events = [ new WorkItemCreated(workItem, context) ];`.

# Error handling

* Return [Result](/results/result.md) for expected failures. Do not throw.
* Use the [Error factories](/results/error-types.md), for example `Error.Validation(...)`.
* Propagate failures with `result.Error.ToFailureResult<T>()`.
* Unwrap values with `IsSuccessGetValue(out var value)`.
* Exceptions are acceptable for programming errors, for example a `null` argument.

# Domain design

* Follow the [aggregate state pattern](/domain/aggregate-state-pattern.md).[^workitem]
* Use `readonly record struct` IDs that wrap a `Guid`, for example `WorkItemId(Guid Value)`.
* Create new IDs with [GuidFactory](/framework/guid-factory.md).
* Validate with FluentValidation inside the aggregate.
* Return domain events from mutations as `Result<(TAggregate, Event[])>`.
* Give enum values explicit numbers with gaps of 10, for example `Backlog = 10`.

# Library code

* Use `ConfigureAwait(false)` on awaits in library code.[^bus]
* Mark concrete framework classes as `sealed`.
* Use constructor injection with `IServiceProvider` only in buses and dispatchers.

[^workitem]: WorkItem.cs
[^bus]: ICommandBus.cs
[^errext]: ErrorExtensions.cs
