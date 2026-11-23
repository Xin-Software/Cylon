namespace Cylon.Domain.WorkItems;

public sealed record WorkItemChildSpecification(
    WorkItemId Id,
    WorkItemId ParentId,
    string Title,
    string Description,
    WorkItemKind Kind,
    WorkItemId[] Dependencies,
    VerificationCriterion[] VerificationCriteria,
    WorkItemDifficulty? Difficulty = null)
{
    internal Result<WorkItem> Create(WorkItem parent, MutationContext context)
    {
        var difficultyError = WorkItemMutations.ValidateCreationDifficulty(Difficulty, context);
        if (difficultyError is not null)
            return difficultyError.ToFailureResult<WorkItem>();

        return WorkItem.New(Id, ParentId, Title, Description, 1, WorkItemStatus.Backlog, Kind,
            Dependencies, VerificationCriteria, context.Now, null, null, 0, parent.PlanId, Difficulty);
    }
}

public static class WorkItemDecompositionOperations
{
    public static Result<(WorkItem, WorkItem[], Event[])> Decompose(
        this WorkItem parent, IEnumerable<WorkItemChildSpecification> children,
        WorkItemHierarchySnapshot hierarchy, MutationContext context)
    {
        var contextError = WorkItemMutations.ValidateContentContext(context, parent);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkItem[], Event[])>();
        if (hierarchy is null || children is null)
            return Error.Validation("Child specifications and a complete hierarchy are required.")
                .ToFailureResult<(WorkItem, WorkItem[], Event[])>();
        var supplied = children.ToArray();
        if (supplied.Length == 0 || supplied.Any(child => child is null))
            return Error.Validation("At least one child specification is required.")
                .ToFailureResult<(WorkItem, WorkItem[], Event[])>();

        var created = new List<WorkItem>();
        foreach (var child in supplied)
        {
            var result = child.Create(parent, context);
            if (!result.IsSuccessGetValue(out var item))
                return result.Error.ToFailureResult<(WorkItem, WorkItem[], Event[])>();
            created.Add(item);
        }
        var createdChildren = created.ToArray();
        var graphResult = hierarchy.ValidateDecomposition(parent, createdChildren);
        if (graphResult.IsFailure)
            return graphResult.Error.ToFailureResult<(WorkItem, WorkItem[], Event[])>();
        var preparedResult = parent.PrepareState(parent.CurrentState with { UpdatedAt = context.Now });
        if (!preparedResult.IsSuccessGetValue(out var prepared))
            return preparedResult.Error.ToFailureResult<(WorkItem, WorkItem[], Event[])>();

        parent.ApplyPreparedState(prepared);
        Event[] events =
        [
            new WorkItemDecomposed(parent, createdChildren, context),
            .. createdChildren.Select(child => new WorkItemCreated(child, context))
        ];
        return (parent, createdChildren, events).ToResult();
    }
}
