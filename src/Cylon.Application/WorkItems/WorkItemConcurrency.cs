using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

internal static class WorkItemConcurrency
{
    public static Error? ValidateExpectedVersion(int? expectedVersion, int? currentVersion = null)
    {
        if (expectedVersion is <= 0)
            return Error.Validation("Expected version must be greater than zero.");
        if (expectedVersion.HasValue && currentVersion.HasValue && expectedVersion.Value != currentVersion.Value)
            return new ConcurrencyError(
                $"Expected work item version {expectedVersion.Value}, but current version is {currentVersion.Value}.");
        return null;
    }
}
