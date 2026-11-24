using FluentValidation;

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

public sealed record KnowledgeRelationship : IEntity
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
        var candidate = new KnowledgeRelationship(id, from, to, relation, origin, evidence, revision, createdAt, updatedAt);
        var validation = Validator.Validate(candidate).ToResult();
        return validation.IsFailure ? validation.Error.ToFailureResult<KnowledgeRelationship>() : candidate.ToResult();
    }

    private static readonly RelationshipValidator Validator = new();

    private sealed class RelationshipValidator : AbstractValidator<KnowledgeRelationship>
    {
        public RelationshipValidator()
        {
            ClassLevelCascadeMode = CascadeMode.Stop;
            RuleFor(edge => edge).Must(edge => edge.Id.Value != Guid.Empty && edge.From.IsValid && edge.To.IsValid)
                .WithMessage("A knowledge relationship requires an identity and valid namespaced endpoints.");
            RuleFor(edge => edge).Must(edge => Enum.IsDefined(edge.Origin)
                && !string.IsNullOrWhiteSpace(edge.Relation) && edge.Evidence is not null)
                .WithMessage("A knowledge relationship requires a valid origin, relation, and evidence.");
            RuleFor(edge => edge).Must(edge => ImportedRelation(edge.Origin) is not { } imported
                || string.Equals(edge.Relation, imported, StringComparison.Ordinal))
                .WithMessage("An imported relationship kind must match its extraction origin.");
            RuleFor(edge => edge).Must(edge => KnowledgeAssertionValidation.Times(edge.Revision, edge.CreatedAt, edge.UpdatedAt))
                .WithMessage("Knowledge relationship revisions and ordered UTC timestamps must be valid.");
        }
    }

    internal static string? ImportedRelation(KnowledgeRelationshipOrigin origin) => origin switch
    {
        KnowledgeRelationshipOrigin.MarkdownLink => "links_to",
        KnowledgeRelationshipOrigin.Provenance => "derived_from",
        KnowledgeRelationshipOrigin.DirectoryContainment => "contained_in",
        _ => null
    };
}
