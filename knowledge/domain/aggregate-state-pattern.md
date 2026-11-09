---
type: Architecture Pattern
title: Aggregate state pattern
description: Aggregates keep an internal immutable State record, validate it with FluentValidation, and change it only through CommitState.
tags: [domain, ddd, validation, pattern]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
verified: { by: process:dotnet-test, at: 2026-11-08T23:00:49Z }
sources:
  - id: workitem
    resource: ../../src/Cylon.Domain/WorkItems/WorkItem.cs
    title: WorkItem.cs
  - id: actor
    resource: ../../src/Cylon.Domain/WorkActors/AgentWorkActor.cs
    title: AgentWorkActor.cs
  - id: mutations
    resource: ../../src/Cylon.Domain/WorkItems/WorkItemMutations.cs
    title: WorkItemMutations.cs
  - id: vre
    resource: ../../src/Cylon.Domain/ValidationResultExtensions.cs
    title: ValidationResultExtensions.cs
---

# Structure

[WorkItem](/domain/work-item.md) and [AgentWorkActor](/domain/work-actors.md) use the same structure.[^workitem][^actor]

| Part                          | Rule                                                              |
|-------------------------------|-------------------------------------------------------------------|
| Aggregate class               | `sealed class`. Identity properties (`Id`, `ParentId`) live on the class. |
| `State`                       | `internal readonly record struct` nested in the aggregate. It holds all mutable data. |
| `CurrentState`                | `internal` property with a `private set`.                         |
| Public properties             | Read-only projections of `CurrentState`, for example `Title => CurrentState.Title`. |
| `State.StateValidator`        | Nested FluentValidation `AbstractValidator<State>`.               |
| `StateValidator()`            | Rules for any valid state.                                        |
| `StateValidator(State current)` | Calls `this()`, then adds rules for a valid transition from `current`. |
| `State.Validate()`            | Validates a new state. Uses a cached static validator.            |
| `State.Validate(State current)` | Validates a transition. Creates a new validator each call.      |
| Factory `New(...)`            | `public static Result<T>`. Validates, then calls the private constructor. |
| `CommitState(State next)`     | `internal`. Validates the transition, then replaces `CurrentState`. |

# Mutations

Mutations live in a separate static class as extension methods, for example `WorkItemMutations`.[^mutations]
Each mutation follows these steps:

1. Read `CurrentState`.
2. Create the next state with a `with` expression.
3. Call `CommitState(next)`.
4. On failure, return the error. The state does not change. No events are returned.
5. On success, return `Result<(TAggregate, Event[])>` with the same instance and the domain events.

Mutations do not add events to the [event sink](/framework/events.md). The caller must do this.

# Validation to Result

`ValidationResultExtensions.ToResult()` converts a FluentValidation `ValidationResult` to `Result<Unit>`.[^vre]
A failure becomes one `ValidationError`. The message joins all error messages with `"; "`.
See [error types](/results/error-types.md).

[^workitem]: WorkItem.cs
[^actor]: AgentWorkActor.cs
[^mutations]: WorkItemMutations.cs
[^vre]: ValidationResultExtensions.cs
