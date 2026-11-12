---
type: C# Type
title: After-commit actions
description: IAfterCommitActions queues side effects that run after a successful top-level command.
resource: ../../libs/Xin.Libs.Framework/IAfterCommitActions.cs
tags: [framework, side-effects, transactions]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: actions
    resource: ../../libs/Xin.Libs.Framework/IAfterCommitActions.cs
    title: IAfterCommitActions.cs
  - id: mw
    resource: ../../libs/Xin.Libs.Framework/Middleware/AfterCommitActionsMiddleware.cs
    title: AfterCommitActionsMiddleware.cs
  - id: di
    resource: ../../libs/Xin.Libs.Framework/ServiceCollectionExtensions.cs
    title: ServiceCollectionExtensions.cs
  - id: notification
    resource: ../../src/Cylon.Api/WorkItems/WorkItemChangesEventHandler.cs
    title: Post-commit work-item change notifications
---

# Contract

`IAfterCommitActions` holds a queue of `Func<CancellationToken, Task<Result<Unit>>>`.[^actions]
Its members are `Enqueue`, `Clear`, and `Drain`.
`AfterCommitActions` is the default implementation.

# Behavior

`AfterCommitActionsMiddleware` is the outermost [command middleware](/framework/command-pipeline.md).[^mw]

1. For a nested command (`Depth > 0`), it calls `next` and does nothing else.
2. For a top-level command, it clears the queue and calls `next`.
3. When the command fails, it clears the queue and returns the failure.
4. When the command succeeds, it runs each action in order.
5. Each action gets `CancellationToken.None`. The request token does not cancel actions.
6. A failed or throwing action causes a log warning only. The command result stays successful.
7. It always clears the queue at the end.

# Usage

Use after-commit actions for side effects that must not run when the transaction rolls back.
The work-item event handler queues SSE notifications through this contract.[^notification]
Other examples include calls to external systems.

# Warning

`AddApplicationFrameworkServices()` does not register `IAfterCommitActions`.[^di]
The middleware needs it. Register it yourself:

```csharp
services.AddScoped<IAfterCommitActions, AfterCommitActions>();
```

[^actions]: IAfterCommitActions.cs
[^mw]: AfterCommitActionsMiddleware.cs
[^di]: ServiceCollectionExtensions.cs
[^notification]: WorkItemChangesEventHandler.cs
