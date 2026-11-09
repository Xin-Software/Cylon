---
type: C# Type
title: Result
description: The Result<T> struct carries a success value or an Error and is the return type of all fallible operations.
resource: ../../libs/Xin.Libs.Results/Result.cs
tags: [results, error-handling, railway]
generated: { by: copilot-sdk/assistant, at: 2026-11-08T23:00:49Z }
verified: { by: process:dotnet-test, at: 2026-11-08T23:00:49Z }
sources:
  - id: result
    resource: ../../libs/Xin.Libs.Results/Result.cs
    title: Result.cs
  - id: result-ext
    resource: ../../libs/Xin.Libs.Results/ResultExtensions.cs
    title: ResultExtensions.cs
  - id: error-ext
    resource: ../../libs/Xin.Libs.Results/ErrorExtensions.cs
    title: ErrorExtensions.cs
---

# Definition

`Result<T>` is a `readonly struct` in the `Xin.Libs.Results` namespace.[^result]
Code in this repository returns `Result<T>` for expected failures.
Code does not throw exceptions for expected failures.

# Schema

| Member       | Type     | Description                                         |
|--------------|----------|-----------------------------------------------------|
| `IsSuccess`  | `bool`   | `true` when the operation succeeded.                |
| `IsFailure`  | `bool`   | The negation of `IsSuccess`.                        |
| `Value`      | `T?`     | The value. It is `default` on failure.              |
| `Error`      | `Error?` | The [error](/results/error-types.md). It is `null` on success. |
| `Success(T)` | static   | Creates a successful result.                        |
| `Failure(Error)` | static | Creates a failed result.                          |

The constructor is private. Use the static factories only.

# Extension methods

`ResultExtensions` adds these members:[^result-ext]

| Member                         | Purpose                                                      |
|--------------------------------|--------------------------------------------------------------|
| `IsSuccessGetValue(out T?)`    | Returns `IsSuccess` and outputs the value. Uses `[NotNullWhen(true)]`. |
| `Match(onSuccess, onFailure)`  | Maps the result to one output value.                         |
| `MatchAsync(...)`              | Async `Match` on a `Task<Result<T>>`. Two overloads.          |
| `BindAsync(onSuccess)`         | Chains an async operation that returns another result.       |
| `ToResult()`                   | Wraps a value, or an awaited `Task<T>`, in a successful result. |
| `ToValueOrThrow(factory?)`     | Returns the value or throws. The default exception is `InvalidOperationException`. |
| `Result<Unit>.Success()`       | Static shortcut for `Result<Unit>.Success(Unit.Value)`.      |

`ErrorExtensions` adds these members on a nullable `Error`:[^error-ext]

| Member                 | Purpose                                                      |
|------------------------|--------------------------------------------------------------|
| `OrUnknown()`          | Returns the error, or `UnknownError.Instance` when it is `null`. |
| `ToFailureResult<T>()` | Converts the error to a failed `Result<T>`.                  |

# Examples

The standard pattern propagates a failure to the caller:

```csharp
var createResult = WorkItem.New(/* ... */);

if (!createResult.IsSuccessGetValue(out var workItem))
    return createResult.Error.ToFailureResult<(WorkItem, Event[])>();

return (workItem, events).ToResult();
```

# Notes

* The library uses C# 14 `extension(...)` blocks. These blocks need the .NET 10 SDK.
* Use [Unit](/results/unit.md) as `T` when an operation has no value.
* Tests use `ToValueOrThrow()` to unwrap results.

[^result]: Result.cs
[^result-ext]: ResultExtensions.cs
[^error-ext]: ErrorExtensions.cs
