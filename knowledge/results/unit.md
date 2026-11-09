---
type: C# Type
title: Unit
description: The Unit struct is the value type for results that carry no value.
resource: ../../libs/Xin.Libs.Results/Unit.cs
tags: [results]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: unit
    resource: ../../libs/Xin.Libs.Results/Unit.cs
    title: Unit.cs
---

# Definition

`Unit` is a `readonly struct` with one value, `Unit.Value`.[^unit]
All `Unit` instances are equal. `ToString()` returns `"()"`.

# Usage

* Use `Result<Unit>` for operations that succeed or fail without a value.
* Use `Result<Unit>.Success()` to create a successful result. See [Result](/results/result.md).
* Event handlers and after-commit actions return `Result<Unit>`. See [events](/framework/events.md).

[^unit]: Unit.cs
