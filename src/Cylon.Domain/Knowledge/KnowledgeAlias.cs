using FluentValidation;

namespace Cylon.Domain.Knowledge;

public readonly record struct KnowledgeAliasId(Guid Value);

public enum KnowledgeAliasOrigin
{
    ImportedName = 10,
    AuthoredAssertion = 20,
    InferredProposal = 30
}

public readonly record struct KnowledgeAliasScope
{
    private KnowledgeAliasScope(string repository, string nameSpace)
    {
        Repository = repository;
        Namespace = nameSpace;
    }

    public string Repository { get; }
    public string Namespace { get; }
    internal bool IsValid => !string.IsNullOrWhiteSpace(Repository) && !string.IsNullOrWhiteSpace(Namespace);

    public static Result<KnowledgeAliasScope> New(string repository, string nameSpace) =>
        !string.IsNullOrWhiteSpace(repository) && !string.IsNullOrWhiteSpace(nameSpace)
            ? new KnowledgeAliasScope(repository, nameSpace).ToResult()
            : Error.Validation("A knowledge alias scope requires exact repository and namespace names.")
                .ToFailureResult<KnowledgeAliasScope>();
}

public sealed record KnowledgeAlias : IEntity
{
    private KnowledgeAlias(
        KnowledgeAliasId id, string name, KnowledgeAliasScope scope, KnowledgeReference target,
        KnowledgeAliasOrigin origin, KnowledgeEvidence evidence, int revision,
        DateTimeOffset createdAt, DateTimeOffset? updatedAt)
    {
        Id = id;
        Name = name;
        Scope = scope;
        Target = target;
        Origin = origin;
        Evidence = evidence;
        Revision = revision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public KnowledgeAliasId Id { get; }
    public string Name { get; }
    public KnowledgeAliasScope Scope { get; }
    public KnowledgeReference Target { get; }
    public KnowledgeAliasOrigin Origin { get; }
    public KnowledgeEvidence Evidence { get; }
    public int Revision { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? UpdatedAt { get; }

    public static Result<KnowledgeAlias> New(
        KnowledgeAliasId id,
        string name,
        KnowledgeAliasScope scope,
        KnowledgeReference target,
        KnowledgeAliasOrigin origin,
        KnowledgeEvidence evidence,
        int revision,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt)
    {
        var candidate = new KnowledgeAlias(id, name, scope, target, origin, evidence, revision, createdAt, updatedAt);
        var validation = Validator.Validate(candidate).ToResult();
        return validation.IsFailure ? validation.Error.ToFailureResult<KnowledgeAlias>() : candidate.ToResult();
    }

    private static readonly AliasValidator Validator = new();

    private sealed class AliasValidator : AbstractValidator<KnowledgeAlias>
    {
        public AliasValidator()
        {
            ClassLevelCascadeMode = CascadeMode.Stop;
            RuleFor(alias => alias).Must(alias => alias.Id.Value != Guid.Empty && !string.IsNullOrWhiteSpace(alias.Name)
                && alias.Scope.IsValid && alias.Target.IsValid)
                .WithMessage("A knowledge alias requires an identity, exact name, scope, and valid target.");
            RuleFor(alias => alias).Must(alias => Enum.IsDefined(alias.Origin) && alias.Evidence is not null)
                .WithMessage("A knowledge alias requires a valid origin and supporting evidence.");
            RuleFor(alias => alias).Must(alias => KnowledgeAssertionValidation.Times(alias.Revision, alias.CreatedAt, alias.UpdatedAt))
                .WithMessage("Knowledge alias revisions and ordered UTC timestamps must be valid.");
        }
    }
}
