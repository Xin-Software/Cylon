namespace Xin.Libs.Results;

public static class ErrorExtensions
{
    extension(Error? error)
    {
        public Error OrUnknown() => error ?? UnknownError.Instance;

        public Result<T> ToFailureResult<T>() => Result<T>.Failure(error.OrUnknown());
    }

    extension(Error)
    {
        public static Error WithMessage(string message) => new Error(message);

        public static BusinessRuleViolationError Business(string message) => new(message);

        public static NotFoundError NotFound(string resourceName, string? id = null) =>
            id is null ? new NotFoundError(resourceName) : NotFoundError.WithId(resourceName, id);

        public static ValidationError Validation(string message) => new(message);

        public static ValidationError Validation(IEnumerable<string> messages) =>
            new(string.Join("; ", messages));

        public static UnauthenticatedError Unauthenticated() => new();

        public static UnauthorizedError Unauthorized() => new();

        public static SystemError System(string message) => new(message);
    }
}
