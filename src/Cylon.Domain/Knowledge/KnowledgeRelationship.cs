namespace Cylon.Domain.Knowledge;

public readonly record struct KnowledgeRelationshipId(Guid Value);

public enum KnowledgeRelationshipOrigin
{
    MarkdownLink = 10,
    Provenance = 20,
    DirectoryContainment = 30,
    AuthoredAssertion = 40,
    InferredProposal = 50
}

public sealed record KnowledgeRelationship
{
    private KnowledgeRelationship(
        KnowledgeRelationshipId id, KnowledgeReference from, KnowledgeReference to,
        string relation, KnowledgeRelationshipOrigin origin, KnowledgeEvidence evidence,
        int revision, DateTimeOffset createdAt, DateTimeOffset? updatedAt)
    {
        Id = id;
        From = from;
        To = to;
        Relation = relation;
        Origin = origin;
        Evidence = evidence;
        Revision = revision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public KnowledgeRelationshipId Id { get; }
    public KnowledgeReference From { get; }
    public KnowledgeReference To { get; }
    public string Relation { get; }
    public KnowledgeRelationshipOrigin Origin { get; }
    public KnowledgeEvidence Evidence { get; }
    public int Revision { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? UpdatedAt { get; }

    public static Result<KnowledgeRelationship> New(
        KnowledgeRelationshipId id,
        KnowledgeReference from,
        KnowledgeReference to,
        string relation,
        KnowledgeRelationshipOrigin origin,
        KnowledgeEvidence evidence,
        int revision,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt)
    {
        if (id.Value == Guid.Empty || !from.IsValid || !to.IsValid)
            return Error.Validation("A knowledge relationship requires an identity and valid namespaced endpoints.")
                .ToFailureResult<KnowledgeRelationship>();
        if (!Enum.IsDefined(origin) || string.IsNullOrWhiteSpace(relation) || evidence is null)
            return Error.Validation("A knowledge relationship requires a valid origin, relation, and evidence.")
                .ToFailureResult<KnowledgeRelationship>();
        var importedRelation = ImportedRelation(origin);
        if (importedRelation is not null && !string.Equals(relation, importedRelation, StringComparison.Ordinal))
            return Error.Validation("An imported relationship kind must match its extraction origin.")
                .ToFailureResult<KnowledgeRelationship>();
        if (!KnowledgeAssertionValidation.Times(revision, createdAt, updatedAt))
            return Error.Validation("Knowledge relationship revisions and ordered UTC timestamps must be valid.")
                .ToFailureResult<KnowledgeRelationship>();

        return new KnowledgeRelationship(
            id, from, to, relation, origin, evidence, revision, createdAt, updatedAt).ToResult();
    }

    internal static string? ImportedRelation(KnowledgeRelationshipOrigin origin) => origin switch
    {
        KnowledgeRelationshipOrigin.MarkdownLink => "links_to",
        KnowledgeRelationshipOrigin.Provenance => "derived_from",
        KnowledgeRelationshipOrigin.DirectoryContainment => "contained_in",
        _ => null
    };
}
