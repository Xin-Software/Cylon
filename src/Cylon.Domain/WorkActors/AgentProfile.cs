using FluentValidation;

namespace Cylon.Domain.WorkActors;

public sealed class AgentProfile : IAggregateRoot
{
    public AgentProfileId Id { get; }

    public string Name { get; }
    public string Provider { get; }
    public string Model { get; }

    private AgentProfile(AgentProfileId id, string name, string provider, string model)
    {
        Id = id;
        Name = name;
        Provider = provider;
        Model = model;
    }

    public static Result<AgentProfile> New(
        AgentProfileId id, string name, string provider, string model)
    {
        if (id.Value == Guid.Empty)
            return Error.Validation("An agent profile ID must not be empty.")
                .ToFailureResult<AgentProfile>();

        var profile = new AgentProfile(id, name, provider, model);
        var validationResult = Validator.Validate(profile).ToResult();
        if (validationResult.IsFailure)
            return validationResult.Error.ToFailureResult<AgentProfile>();

        return profile.ToResult();
    }

    private sealed class ProfileValidator : AbstractValidator<AgentProfile>
    {
        public ProfileValidator()
        {
            RuleFor(profile => profile.Name).NotEmpty();
            RuleFor(profile => profile.Provider).NotEmpty();
            RuleFor(profile => profile.Model).NotEmpty();
        }
    }

    private static readonly ProfileValidator Validator = new();
}

public readonly record struct AgentProfileId(Guid Value);