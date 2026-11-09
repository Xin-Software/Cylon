---
type: C# Type
title: Decision
description: The Decision struct records whether an action is allowed, with an optional reason for a denial.
resource: ../../libs/Xin.Libs.Results/Decision.cs
tags: [results, business-rules]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: decision
    resource: ../../libs/Xin.Libs.Results/Decision.cs
    title: Decision.cs
  - id: decision-ext
    resource: ../../libs/Xin.Libs.Results/DecisionExtensions.cs
    title: DecisionExtensions.cs
---

# Definition

`Decision` is a `readonly struct`.[^decision]
It is the result of a business-rule check that has no value.

| Member              | Description                                   |
|---------------------|-----------------------------------------------|
| `IsAllowed`         | `true` when the action is allowed.            |
| `IsDenied`          | The negation of `IsAllowed`.                  |
| `Reason`            | The denial reason, or `null`.                 |
| `Allow()`           | Creates an allowed decision.                  |
| `Deny(reason)`      | Creates a denied decision.                    |

# Extension methods

`DecisionExtensions` adds these members:[^decision-ext]

* `IsDeniedGetReason(out string reason)` returns `true` for a denial. The reason defaults to "No reason provided.".
* `ToFailedResult<T>()` converts a denial to a failed [Result](/results/result.md) with a `BusinessRuleViolationError`.
* `ToFailedResult<T>()` throws `InvalidOperationException` when the decision is allowed.

# Usage

No code in `src/` uses `Decision` yet.

[^decision]: Decision.cs
[^decision-ext]: DecisionExtensions.cs
