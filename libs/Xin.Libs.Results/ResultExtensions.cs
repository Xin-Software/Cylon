using System.Diagnostics.CodeAnalysis;

namespace Xin.Libs.Results;

public static class ResultExtensions
{
    /// <summary>
    /// Returns true if the result is a success and outputs the value, otherwise returns false and outputs default.
    /// </summary>
    /// <typeparam name="T">The type of the value contained in the result.</typeparam>
    /// <param name="result">The result to check.</param>
    /// <param name="value">The output value if the result is successful, otherwise default.</param>
    /// <returns>True if the result is successful, otherwise false.</returns>
    public static bool IsSuccessGetValue<T>(this Result<T> result, [NotNullWhen(true)] out T? value)
    {
        value = result.IsSuccess ? result.Value : default;
        return result.IsSuccess;
    }

    /// <summary>
    /// Matches the result and executes the appropriate function based on success or failure.
    /// </summary>
    /// <typeparam name="T">The type of the value contained in the result.</typeparam>
    /// <typeparam name="TOut">The type of the output value.</typeparam>
    /// <param name="result">The result to match.</param>
    /// <param name="onSuccess">The function to execute if the result is successful.</param>
    /// <param name="onFailure">The function to execute if the result is a failure.</param>
    /// <returns>The output value from the executed function.</returns>
    public static TOut Match<T, TOut>(
        this Result<T> result,
        Func<T, TOut> onSuccess,
        Func<Error, TOut> onFailure
    )
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        return result.IsSuccess ? onSuccess(result.Value!) : onFailure(result.Error.OrUnknown());
    }

    public static async Task<TOut> MatchAsync<T, TOut>(
        this Task<Result<T>> task,
        Func<T, Task<TOut>> onSuccess,
        Func<Error, Task<TOut>> onFailure
    )
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        var result = await task.ConfigureAwait(false);
        return result.IsSuccess
            ? await onSuccess(result.Value!).ConfigureAwait(false)
            : await onFailure(result.Error.OrUnknown()).ConfigureAwait(false);
    }

    public static async Task<TOut> MatchAsync<T, TOut>(
        this Task<Result<T>> task,
        Func<T, Task<TOut>> onSuccess,
        Func<Error, TOut> onFailure
    )
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        var result = await task.ConfigureAwait(false);
        return result.IsSuccess
            ? await onSuccess(result.Value!).ConfigureAwait(false)
            : await Task.FromResult(onFailure(result.Error.OrUnknown())).ConfigureAwait(false);
    }

    public static async Task<Result<TOut>> BindAsync<T, TOut>(
        this Task<Result<T>> task,
        Func<T, Task<Result<TOut>>> onSuccess
    )
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(onSuccess);

        var result = await task.ConfigureAwait(false);
        return result.IsSuccess
            ? await onSuccess(result.Value!).ConfigureAwait(false)
            : await Task.FromResult(result.Error.ToFailureResult<TOut>()).ConfigureAwait(false);
    }

    /// <summary>
    /// Converts a value to a successful Result.
    /// </summary>
    /// <typeparam name="TBase">The type of the value.</typeparam>
    /// <param name="value">The value to convert.</param>
    /// <returns>A successful Result containing the value.</returns>
    public static Result<TBase> ToResult<TBase>(this TBase value) => Result<TBase>.Success(value);

    /// <summary>
    /// Awaits a value and converts it to a successful Result.
    /// </summary>
    /// <typeparam name="TBase">The type of the value.</typeparam>
    /// <param name="task">The task producing the value to convert.</param>
    /// <returns>A task producing a successful Result containing the value.</returns>
    public static async Task<Result<TBase>> ToResult<TBase>(this Task<TBase> task) =>
        (await task).ToResult();

    /// <summary>
    /// Tries to get the value from a Result, throwing an exception if the Result is a failure.
    /// </summary>
    /// <typeparam name="TBase">The type of the value contained in the Result.</typeparam>
    /// <param name="result">The Result to get the value from.</param>
    /// <param name="exceptionFactory">An optional function to create an exception based on the error if the Result is a failure.</param>
    /// <returns>The value contained in the Result if it is a success.</returns>
    /// <exception cref="InvalidOperationException">Thrown if the Result is a failure and no exception factory is provided.</exception>
    public static T ToValueOrThrow<T>(
        this Result<T> result,
        Func<Error, Exception>? exceptionFactory = null
    )
    {
        if (result.IsFailure)
            throw exceptionFactory?.Invoke(result.Error!)
                ?? new InvalidOperationException(
                    $"Cannot get value from a failed Result: {result.Error}"
                );

        return result.Value!;
    }

    extension(Result<Unit>)
    {
        /// <summary>
        /// Convenience method to create a successful Result with no value (Unit).
        /// </summary>
        /// <returns>A successful Result with no value.</returns>
        public static Result<Unit> Success() => Result<Unit>.Success(Unit.Value);
    }
}
