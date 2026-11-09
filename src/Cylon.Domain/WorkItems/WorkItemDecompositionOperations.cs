namespace Cylon.Domain.WorkItems;

public sealed record WorkItemChildSpecification(
    WorkItemId Id,
    WorkItemId ParentId,
    string Title,
    string Description,
    WorkItemKind Kind,
    WorkItemId[] Dependencies,
    VerificationCriterion[] VerificationCriteria);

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
            var result = WorkItem.New(child.Id, child.ParentId, child.Title, child.Description, 1,
                WorkItemStatus.Backlog, child.Kind, child.Dependencies, child.VerificationCriteria,
                context.Now, null, null, 0, parent.PlanId);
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
