using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;

namespace Cylon.Domain.WorkExecutions;

public static class WorkExecutionOperations
{
    public static Result<(WorkItem, WorkExecution, Event[])> StartExecution(
        this WorkItem item, WorkActor executor, IEnumerable<WorkItem> dependencies,
        string? provider, string? model, MutationContext context)
    {
        var contextError = ValidateContext(item, executor, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (item.Status is not (WorkItemStatus.Ready or WorkItemStatus.Rejected)
            || item.CurrentExecutionId.HasValue)
            return Error.Validation("Execution requires a ready or rejected item without an active execution or pending review.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (!executor.IsActive)
            return Error.Validation("An active executor is required.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (dependencies is null)
            return Error.Validation("Declared dependency items are required.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        var supplied = dependencies.ToArray();
        var declared = item.Dependencies;
        if (supplied.Any(dependency => dependency is null)
            || supplied.Length != declared.Length
            || supplied.Select(dependency => dependency.Id).Distinct().Count() != supplied.Length
            || supplied.Any(dependency => !declared.Contains(dependency.Id)
                || dependency.Status != WorkItemStatus.Done || dependency.PlanId != item.PlanId))
            return Error.Validation("Every declared dependency must be supplied exactly once, be done, and belong to the same plan.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (item.AttemptCount == int.MaxValue)
            return Error.Validation("The attempt count cannot be increased further.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        var createResult = WorkExecution.New(new WorkExecutionId(GuidFactory.New()), item.Id, executor.Id,
            executor.Kind, item.AttemptCount + 1, provider, model, 1, context.Now, null, null, null);
        if (!createResult.IsSuccessGetValue(out var execution))
            return createResult.Error.ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        var oldStatus = item.Status;
        var prepareResult = item.PrepareState(item.CurrentState with
        {
            Status = WorkItemStatus.InProgress,
            CurrentExecutionId = execution.Id,
            AttemptCount = execution.AttemptNumber,
            UpdatedAt = context.Now
        });
        if (!prepareResult.IsSuccessGetValue(out var prepared))
            return prepareResult.Error.ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        item.ApplyPreparedState(prepared);
        Event[] events = [
            new WorkExecutionStarted(execution, context),
            new WorkItemExecutionStarted(item, execution, oldStatus, context)
        ];
        return (item, execution, events).ToResult();
    }

    public static Result<(WorkItem, WorkExecution, Event[])> CompleteExecution(
        this WorkItem item, WorkExecution execution, WorkActor executor,
        WorkExecutionOutcome outcome, string summary, MutationContext context)
    {
        var contextError = ValidateContext(item, executor, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (execution is null || execution.ExecutorId != executor.Id || execution.ExecutorKind != executor.Kind)
            return Error.Validation("Only the owning executor can complete an execution.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (item.Status != WorkItemStatus.InProgress || execution.WorkItemId != item.Id
            || item.CurrentExecutionId != execution.Id || item.AttemptCount != execution.AttemptNumber)
            return Error.Validation("The execution must match the item's current attempt.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        var executionResult = execution.PrepareCompletion(outcome, summary, context.Now);
        if (!executionResult.IsSuccessGetValue(out var preparedExecution))
            return executionResult.Error.ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        var itemResult = item.PrepareState(item.CurrentState with
        {
            Status = WorkItemStatus.AwaitingReview,
            UpdatedAt = context.Now
        });
        if (!itemResult.IsSuccessGetValue(out var preparedItem))
            return itemResult.Error.ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        // Both changes are validated before either aggregate changes.
        execution.ApplyPreparedCompletion(preparedExecution);
        item.ApplyPreparedState(preparedItem);
        Event[] events = [
            new WorkExecutionCompleted(execution, context),
            new WorkItemExecutionCompleted(item, execution, context)
        ];
        return (item, execution, events).ToResult();
    }

    private static ValidationError? ValidateContext(WorkItem? item, WorkActor? executor, MutationContext? context)
    {
        var contextError = WorkActorMutations.ValidateContext(context);
        if (contextError is not null)
            return contextError;
        if (item is null || executor is null)
            return Error.Validation("A work item and executor are required.");
        if (executor.Id != context!.ActorId)
            return Error.Validation("The executor must match the mutation actor.");
        if (context.Now < (item.UpdatedAt ?? item.CreatedAt))
            return Error.Validation("The mutation time must not precede the latest item change.");
        return null;
    }
}
