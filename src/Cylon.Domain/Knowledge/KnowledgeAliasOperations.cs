namespace Cylon.Domain.Knowledge;

public static class KnowledgeAliasOperations
{
    public static Result<(KnowledgeAlias, Event[])> Create(
        string name,
        KnowledgeAliasScope scope,
        KnowledgeReference target,
        KnowledgeAliasOrigin origin,
        KnowledgeEvidence evidence,
        KnowledgeMutationContext context)
    {
        var error = KnowledgeAssertionValidation.Context(context);
        if (error is not null)
            return error.ToFailureResult<(KnowledgeAlias, Event[])>();
        var result = KnowledgeAlias.New(new(GuidFactory.New()), name, scope, target, origin, evidence, 1, context.Now, null);
        if (!result.IsSuccessGetValue(out var alias))
            return result.Error.ToFailureResult<(KnowledgeAlias, Event[])>();

        Event[] events = [new KnowledgeAliasCreated(alias, context)];
        return (alias, events).ToResult();
    }

    public static Result<(KnowledgeAlias, Event[])> Update(
        this KnowledgeAlias alias,
        int expectedRevision,
        string name,
        KnowledgeAliasScope scope,
        KnowledgeReference target,
        KnowledgeAliasOrigin origin,
        KnowledgeEvidence evidence,
        KnowledgeMutationContext context)
    {
        if (alias is null)
            return Error.Validation("A knowledge alias is required.").ToFailureResult<(KnowledgeAlias, Event[])>();
        var error = KnowledgeAssertionValidation.Context(context, alias.UpdatedAt ?? alias.CreatedAt);
        if (error is not null)
            return error.ToFailureResult<(KnowledgeAlias, Event[])>();
        if (expectedRevision != alias.Revision)
            return Error.Validation("Knowledge alias revision conflict.").ToFailureResult<(KnowledgeAlias, Event[])>();
        var result = KnowledgeAlias.New(
            alias.Id, name, scope, target, origin, evidence, alias.Revision, alias.CreatedAt, alias.UpdatedAt);
        if (!result.IsSuccessGetValue(out var candidate))
            return result.Error.ToFailureResult<(KnowledgeAlias, Event[])>();
        if (candidate == alias)
            return (alias, Array.Empty<Event>()).ToResult();
        if (alias.Revision == int.MaxValue)
            return Error.Validation("The knowledge alias revision cannot be increased further.")
                .ToFailureResult<(KnowledgeAlias, Event[])>();

        var revisionResult = KnowledgeAlias.New(
            alias.Id, name, scope, target, origin, evidence, alias.Revision + 1, alias.CreatedAt, context.Now);
        if (!revisionResult.IsSuccessGetValue(out var updated))
            return revisionResult.Error.ToFailureResult<(KnowledgeAlias, Event[])>();
        Event[] events = [new KnowledgeAliasUpdated(alias, updated, context)];
        return (updated, events).ToResult();
    }
}
