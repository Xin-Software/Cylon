namespace Cylon.Domain.Knowledge;

public sealed record KnowledgeAliasCreated : Event
{
    internal KnowledgeAliasCreated(KnowledgeAlias alias, KnowledgeMutationContext context)
    {
        Alias = alias;
        Actor = context.Actor;
        OccurredAtUtc = context.Now;
    }

    public KnowledgeAlias Alias { get; }
    public string Actor { get; }
}

public sealed record KnowledgeAliasUpdated : Event
{
    internal KnowledgeAliasUpdated(KnowledgeAlias previousAlias, KnowledgeAlias alias, KnowledgeMutationContext context)
    {
        PreviousAlias = previousAlias;
        Alias = alias;
        Actor = context.Actor;
        OccurredAtUtc = context.Now;
    }

    public KnowledgeAlias PreviousAlias { get; }
    public KnowledgeAlias Alias { get; }
    public string Actor { get; }
}
