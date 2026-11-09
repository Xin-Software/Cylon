namespace Cylon.Domain.Knowledge;

public sealed record KnowledgeRelationshipCreated : Event
{
    internal KnowledgeRelationshipCreated(KnowledgeRelationship relationship, KnowledgeMutationContext context)
    {
        Relationship = relationship;
        Actor = context.Actor;
        OccurredAtUtc = context.Now;
    }

    public KnowledgeRelationship Relationship { get; }
    public string Actor { get; }
}

public sealed record KnowledgeRelationshipUpdated : Event
{
    internal KnowledgeRelationshipUpdated(
        KnowledgeRelationship previousRelationship,
        KnowledgeRelationship relationship,
        KnowledgeMutationContext context)
    {
        PreviousRelationship = previousRelationship;
        Relationship = relationship;
        Actor = context.Actor;
        OccurredAtUtc = context.Now;
    }

    public KnowledgeRelationship PreviousRelationship { get; }
    public KnowledgeRelationship Relationship { get; }
    public string Actor { get; }
}
