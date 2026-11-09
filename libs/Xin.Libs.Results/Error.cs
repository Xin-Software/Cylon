namespace Xin.Libs.Results;

public record Error(string Message);

public record UnknownError() : Error("An unknown error has occurred.")
{
    public static UnknownError Instance { get; } = new();
}

public record BusinessRuleViolationError(string Message) : Error(Message);

public record ConcurrencyError(string Message) : Error(Message);

public record NotFoundError(string ResourceName) : Error($"{ResourceName} was not found.")
{
    public static NotFoundError WithId(string resourceName, string id) =>
        new($"{resourceName} with ID '{id}' was not found.");
}

public record ValidationError(string Message) : Error(Message);

public record UnauthenticatedError() : Error("Not authenticated.");

public record UnauthorizedError() : Error("Unauthorized access.");

public record SystemError(string Message) : Error(Message);
