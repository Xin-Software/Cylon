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

public sealed record KnowledgeAlias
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
        if (id.Value == Guid.Empty || string.IsNullOrWhiteSpace(name) || !scope.IsValid || !target.IsValid)
            return Error.Validation("A knowledge alias requires an identity, exact name, scope, and valid target.")
                .ToFailureResult<KnowledgeAlias>();
        if (!Enum.IsDefined(origin) || evidence is null)
            return Error.Validation("A knowledge alias requires a valid origin and supporting evidence.")
                .ToFailureResult<KnowledgeAlias>();
        if (!KnowledgeAssertionValidation.Times(revision, createdAt, updatedAt))
            return Error.Validation("Knowledge alias revisions and ordered UTC timestamps must be valid.")
                .ToFailureResult<KnowledgeAlias>();

        return new KnowledgeAlias(id, name, scope, target, origin, evidence, revision, createdAt, updatedAt).ToResult();
    }
}
