---
type: C# Type
title: Error types
description: The Error record hierarchy and the static factory methods on Error.
resource: ../../libs/Xin.Libs.Results/Error.cs
tags: [results, error-handling]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
sources:
  - id: error
    resource: ../../libs/Xin.Libs.Results/Error.cs
    title: Error.cs
  - id: error-ext
    resource: ../../libs/Xin.Libs.Results/ErrorExtensions.cs
    title: ErrorExtensions.cs
---

# Hierarchy

All errors are records that derive from `record Error(string Message)`.[^error]

| Type                         | Message                                   | Factory                         |
|------------------------------|-------------------------------------------|---------------------------------|
| `Error`                      | Caller-supplied.                          | `Error.WithMessage(message)`    |
| `UnknownError`               | "An unknown error has occurred."          | `UnknownError.Instance`         |
| `BusinessRuleViolationError` | Caller-supplied.                          | `Error.Business(message)`       |
| `ConcurrencyError`           | Caller-supplied stale-version message.    | Construct with `new ConcurrencyError(message)` |
| `NotFoundError`              | "{ResourceName} was not found." or "{ResourceName} with ID '{id}' was not found." | `Error.NotFound(name, id?)` |
| `ValidationError`            | Caller-supplied, or messages joined with `"; "`. | `Error.Validation(message)` or `Error.Validation(messages)` |
| `UnauthenticatedError`       | "Not authenticated."                      | `Error.Unauthenticated()`       |
| `UnauthorizedError`          | "Unauthorized access."                    | `Error.Unauthorized()`          |
| `SystemError`                | Caller-supplied.                          | `Error.System(message)`         |

The factories are static members in a C# 14 `extension(Error)` block.[^error-ext]

# Usage in the domain

* Validation failures use `ValidationError`. See [aggregate state pattern](/domain/aggregate-state-pattern.md).
* A denied [Decision](/results/decision.md) converts to `BusinessRuleViolationError`.
* Stale work-item versions and stale work-item saves use `ConcurrencyError`.
* The [command bus](/framework/command-bus.md) replaces a `null` error with `UnknownError`.

[^error]: Error.cs
[^error-ext]: ErrorExtensions.cs
