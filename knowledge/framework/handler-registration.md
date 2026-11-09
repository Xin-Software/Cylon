---
type: C# Type
title: Handler registration
description: IServiceCollection extension methods that register framework services, middleware, and handlers by assembly scan.
resource: ../../libs/Xin.Libs.Framework/ServiceCollectionExtensions.cs
tags: [framework, dependency-injection]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: di
    resource: ../../libs/Xin.Libs.Framework/ServiceCollectionExtensions.cs
    title: ServiceCollectionExtensions.cs
---

# Methods

All registrations use the scoped lifetime.[^di]

| Method                                   | Registers                                                    |
|------------------------------------------|--------------------------------------------------------------|
| `AddApplicationFrameworkServices()`      | `ICommandBus`, `IQueryBus`, `IEventSink`, `IUnitOfWorkExecutionContext`. |
| `AddApplicationFrameworkMiddleware()`    | The three [command middlewares](/framework/command-pipeline.md) as open generics. |
| `AddCommandHandlersFromAssembly(asm)`    | Each concrete `ICommandHandler<,>` implementation.           |
| `AddQueryHandlersFromAssembly(asm)`      | Each concrete `IQueryHandler<,>` implementation.             |
| `AddEventHandlersFromAssembly(asm)`      | Each concrete `IEventHandler<TEvent>` as a keyed `IEventHandler`, key `typeof(TEvent)`. |

# Examples

```csharp
services
    .AddApplicationFrameworkServices()
    .AddApplicationFrameworkMiddleware()
    .AddCommandHandlersFromAssembly(typeof(SomeHandler).Assembly)
    .AddQueryHandlersFromAssembly(typeof(SomeHandler).Assembly)
    .AddEventHandlersFromAssembly(typeof(SomeHandler).Assembly);

services.AddScoped<IAfterCommitActions, AfterCommitActions>();
services.AddScoped<IUnitOfWork, MyUnitOfWork>();
```

# Required manual registrations

* `IAfterCommitActions`. See [after-commit actions](/framework/after-commit-actions.md).
* `IUnitOfWork`. See [unit of work](/framework/unit-of-work.md).
* `ILogger<T>`, from the host logging setup.

[^di]: ServiceCollectionExtensions.cs
