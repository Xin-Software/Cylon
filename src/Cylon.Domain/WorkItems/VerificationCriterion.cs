using FluentValidation;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cylon.Domain.WorkItems;

public sealed record VerificationCriterion : IEntity
{
    private static readonly CriterionValidator Validator = new();

    public VerificationCriterionId Id { get; }
    public string Description { get; }
    public VerificationMethod VerificationMethod { get; }
    public string? VerificationHint { get; }

    private VerificationCriterion(
        (VerificationCriterionId Id, string Description, VerificationMethod Method, string? Hint) values)
    {
        Id = values.Id;
        Description = values.Description;
        VerificationMethod = values.Method;
        VerificationHint = values.Hint;
    }

    [JsonConstructor]
    internal VerificationCriterion(
        VerificationCriterionId id, string description, VerificationMethod verificationMethod, string? verificationHint)
        : this((id, description, verificationMethod, verificationHint))
    {
        var validation = Validator.Validate(this).ToResult();
        if (validation.IsFailure)
            throw new JsonException(validation.Error!.Message);
    }

    public static Result<VerificationCriterion> New(
        VerificationCriterionId id, string description, VerificationMethod method, string? hint = null)
    {
        var criterion = new VerificationCriterion((id, description, method, hint));
        var validation = Validator.Validate(criterion).ToResult();
        return validation.IsFailure
            ? validation.Error.ToFailureResult<VerificationCriterion>()
            : criterion.ToResult();
    }

    internal static bool IsValidContent(string? description, VerificationMethod method) =>
        !string.IsNullOrWhiteSpace(description) && Enum.IsDefined(method);

    private sealed class CriterionValidator : AbstractValidator<VerificationCriterion>
    {
        public CriterionValidator()
        {
            ClassLevelCascadeMode = CascadeMode.Stop;
            RuleFor(criterion => criterion.Id.Value).NotEmpty()
                .WithMessage("Verification criterion IDs must not be empty.");
            RuleFor(criterion => criterion)
                .Must(criterion => IsValidContent(criterion.Description, criterion.VerificationMethod))
                .WithMessage("Verification criteria require a description and a valid verification method.");
        }
    }
}

public readonly record struct VerificationCriterionId(Guid Value);

public enum VerificationMethod
{
    Manual = 10,
    Automated = 20,
    AgentReview = 30
}
