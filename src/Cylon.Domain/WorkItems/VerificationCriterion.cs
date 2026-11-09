namespace Cylon.Domain.WorkItems;

public sealed record VerificationCriterion
{
    public required VerificationCriterionId Id { get; init; }
    public required string Description { get; init; }
    public VerificationMethod VerificationMethod { get; init; }
    public string? VerificationHint { get; init; }

    internal static bool IsValidContent(string? description, VerificationMethod method) =>
        !string.IsNullOrWhiteSpace(description) && Enum.IsDefined(method);
}

public readonly record struct VerificationCriterionId(Guid Value);

public enum VerificationMethod
{
    Manual = 10,
    Automated = 20,
    AgentReview = 30
}
