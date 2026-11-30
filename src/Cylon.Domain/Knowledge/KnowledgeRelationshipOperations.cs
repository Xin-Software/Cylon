namespace Cylon.Domain.Knowledge;

public static class KnowledgeRelationshipOperations
{
    public static Result<(KnowledgeRelationship, Event[])> Create(
        KnowledgeReference from,
        KnowledgeReference to,
        KnowledgeRelationshipOrigin origin,
        KnowledgeEvidence evidence,
        KnowledgeMutationContext context,
        string? relation = null)
    {
        var error = KnowledgeAssertionValidation.Context(context);
        if (error is not null)
            return error.ToFailureResult<(KnowledgeRelationship, Event[])>();
        var result = KnowledgeRelationship.New(
            new(GuidFactory.New()), from, to, relation ?? KnowledgeRelationship.ImportedRelation(origin)!,
            origin, evidence, 1, context.Now, null);
        if (!result.IsSuccessGetValue(out var relationship))
            return result.Error.ToFailureResult<(KnowledgeRelationship, Event[])>();

        Event[] events = [new KnowledgeRelationshipCreated(relationship, context)];
        return (relationship, events).ToResult();
    }

    public static Result<(KnowledgeRelationship, Event[])> Update(
        this KnowledgeRelationship relationship,
        int expectedRevision,
        KnowledgeReference from,
        KnowledgeReference to,
        string relation,
        KnowledgeRelationshipOrigin origin,
        KnowledgeEvidence evidence,
        KnowledgeMutationContext context)
    {
        if (relationship is null)
            return Error.Validation("A knowledge relationship is required.")
                .ToFailureResult<(KnowledgeRelationship, Event[])>();
        var error = KnowledgeAssertionValidation.Context(context, relationship.UpdatedAt ?? relationship.CreatedAt);
        if (error is not null)
            return error.ToFailureResult<(KnowledgeRelationship, Event[])>();
        if (expectedRevision != relationship.Revision)
            return Error.Validation("Knowledge relationship revision conflict.")
                .ToFailureResult<(KnowledgeRelationship, Event[])>();
        var result = KnowledgeRelationship.New(
            relationship.Id, from, to, relation, origin, evidence, relationship.Revision,
            relationship.CreatedAt, relationship.UpdatedAt);
        if (!result.IsSuccessGetValue(out var candidate))
            return result.Error.ToFailureResult<(KnowledgeRelationship, Event[])>();
        if (candidate == relationship)
            return (relationship, Array.Empty<Event>()).ToResult();
        if (relationship.Revision == int.MaxValue)
            return Error.Validation("The knowledge relationship revision cannot be increased further.")
                .ToFailureResult<(KnowledgeRelationship, Event[])>();

        var revisionResult = KnowledgeRelationship.New(
            relationship.Id, from, to, relation, origin, evidence,
            relationship.Revision + 1, relationship.CreatedAt, context.Now);
        if (!revisionResult.IsSuccessGetValue(out var updated))
            return revisionResult.Error.ToFailureResult<(KnowledgeRelationship, Event[])>();
        Event[] events = [new KnowledgeRelationshipUpdated(relationship, updated, context)];
        return (updated, events).ToResult();
    }
}
