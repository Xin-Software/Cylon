---
type: Architecture Pattern
title: Command pipeline
description: The three built-in command middlewares, their order, and how they share the unit-of-work depth counter.
tags: [framework, middleware, cqrs, transactions]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: after-commit
    resource: ../../libs/Xin.Libs.Framework/Middleware/AfterCommitActionsMiddleware.cs
    title: AfterCommitActionsMiddleware.cs
  - id: uow
    resource: ../../libs/Xin.Libs.Framework/Middleware/UnitOfWorkMiddleware.cs
    title: UnitOfWorkMiddleware.cs
  - id: dispatch
    resource: ../../libs/Xin.Libs.Framework/Middleware/DispatchEventsMiddleware.cs
    title: DispatchEventsMiddleware.cs
  - id: bus
    resource: ../../libs/Xin.Libs.Framework/ICommandBus.cs
    title: ICommandBus.cs
---

# Order

The [command bus](/framework/command-bus.md) sorts middleware by `Order`, ascending.
The lowest `Order` is the outermost layer.[^bus]

| Order | Middleware                     | Role                                                        |
|-------|--------------------------------|-------------------------------------------------------------|
| -1    | `AfterCommitActionsMiddleware` | Runs [after-commit actions](/framework/after-commit-actions.md) when the command succeeds. |
| 0     | `UnitOfWorkMiddleware`         | Wraps the inner pipeline in a [unit of work](/framework/unit-of-work.md). |
| 100   | `DispatchEventsMiddleware`     | Dispatches [events](/framework/events.md) after the handler succeeds. |

```
AfterCommitActions (-1)
  └─ UnitOfWork (0)            ── transaction starts
       └─ DispatchEvents (100)
            └─ Handler
       ◄─ events dispatched     ── still inside the transaction
  ◄─ transaction committed
◄─ after-commit actions run
```

# Behavior

* `AfterCommitActionsMiddleware` does nothing extra when `Depth > 0`.[^after-commit]
* `UnitOfWorkMiddleware` calls `next` directly for an `IOutsideUnitOfWorkCommand`.[^uow]
* `UnitOfWorkMiddleware` otherwise calls `IUnitOfWork.ExecuteAsync`.
* `DispatchEventsMiddleware` returns a handler failure without dispatch.[^dispatch]
* `DispatchEventsMiddleware` skips dispatch when `Depth > 1`.
* An event-handler failure becomes the command result. The unit of work can then roll back.

# Depth semantics (inferred)

The middlewares read `IUnitOfWorkExecutionContext.Depth`.
No code in the repository calls `IUnitOfWorkExecutionContext.Enter()`.
The `IUnitOfWork` implementation must call `Enter()` for the depth checks to work.
With that assumption, the checks mean the following:

| Depth seen by middleware | Meaning                         | Effect                                                  |
|--------------------------|---------------------------------|---------------------------------------------------------|
| 0 at `AfterCommit`       | Top-level command.              | Owns and runs the after-commit queue.                   |
| 1 at `DispatchEvents`    | Top-level command in its unit of work. | Dispatches events.                               |
| Greater than 1           | Nested command sent by a handler. | The outer command dispatches the events later.        |

# Registration

`AddApplicationFrameworkMiddleware()` registers all three middlewares as open generics.
See [handler registration](/framework/handler-registration.md).

[^after-commit]: AfterCommitActionsMiddleware.cs
[^uow]: UnitOfWorkMiddleware.cs
[^dispatch]: DispatchEventsMiddleware.cs
[^bus]: ICommandBus.cs
