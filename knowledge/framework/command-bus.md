---
type: C# Type
title: Command bus
description: ICommandBus resolves a command handler, wraps it in ordered middleware, and returns a Result.
resource: ../../libs/Xin.Libs.Framework/ICommandBus.cs
tags: [framework, cqrs, commands]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: bus
    resource: ../../libs/Xin.Libs.Framework/ICommandBus.cs
    title: ICommandBus.cs
  - id: command
    resource: ../../libs/Xin.Libs.Framework/ICommand.cs
    title: ICommand.cs
  - id: handler
    resource: ../../libs/Xin.Libs.Framework/ICommandHandler.cs
    title: ICommandHandler.cs
---

# Contracts

| Type                                   | Role                                                     |
|----------------------------------------|----------------------------------------------------------|
| `ICommand<TResult>`                    | Marker interface for a command with result type `TResult`.[^command] |
| `ICommandHandler<TCommand, TOut>`      | Handles one command type. Returns `Task<Result<TOut>>`.[^handler] |
| `ICommandMiddleware<TCommand, TOut>`   | Wraps the handler. Has an `int Order`. See [command pipeline](/framework/command-pipeline.md). |
| `ICommandBus`                          | Entry point: `SendAsync<TCommand, TOut>(command, ct)`.   |
| `IOutsideUnitOfWorkCommand`            | Marker that skips the [unit of work](/framework/unit-of-work.md). |

# Behavior of CommandBus.SendAsync

1. The bus resolves exactly one `ICommandHandler<TCommand, TOut>`. It throws when no handler is registered.[^bus]
2. The bus resolves all `ICommandMiddleware<TCommand, TOut>` services and sorts them by `Order`, ascending.
3. The bus wraps the handler so that the lowest `Order` is the outermost layer.
4. The bus runs the pipeline.
5. On failure, the bus replaces a `null` error with `UnknownError`.

# Examples

```csharp
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkItems;

var context = new MutationContext(actorId, DateTimeOffset.UtcNow);
var result = await commandBus.SendAsync<CancelWorkItemCommand, WorkItemIdResponse>(
    new(itemId, "No longer needed", context), ct);
```

`itemId` and `actorId` are GUIDs for stored records.
The successful response exposes the item GUID through `result.Value.Id`.
The caller must give both generic arguments. C# cannot infer `TOut` from the command.

# Notes

* Public messages and named responses reside in `src/Cylon.Application.Contracts/`.
* Handlers reside in `src/Cylon.Application/`; discover handlers from that assembly, not from the Contracts assembly.
* Register handlers with [handler registration](/framework/handler-registration.md).

[^bus]: ICommandBus.cs
[^command]: ICommand.cs
[^handler]: ICommandHandler.cs
