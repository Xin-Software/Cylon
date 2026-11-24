using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;

namespace Cylon.Domain.WorkExecutions;

public static class WorkExecutionOperations
{
    public static Result<(WorkItem, WorkExecution, Event[])> StartExecution(
        this WorkItem item, IEnumerable<WorkItem> dependencies,
        string? provider, string? model, MutationContext context, string? requestedModel = null)
    {
        if (context?.Attribution is null)
            return Error.Validation("Caller attribution is required.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        return StartCore(item, dependencies, provider, model, context, requestedModel: requestedModel);
    }

    // Legacy callers retain their actor checks until application handlers migrate.
    public static Result<(WorkItem, WorkExecution, Event[])> StartExecution(
        this WorkItem item, WorkActor executor, IEnumerable<WorkItem> dependencies,
        string? provider, string? model, MutationContext context)
    {
        var contextError = ValidateLegacyExecutor(executor, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (!executor.IsActive)
            return Error.Validation("An active executor is required.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        return StartCore(item, dependencies, provider, model, context, executor);
    }

    private static Result<(WorkItem, WorkExecution, Event[])> StartCore(
        WorkItem item, IEnumerable<WorkItem> dependencies,
        string? provider, string? model, MutationContext context, WorkActor? legacyExecutor = null,
        string? requestedModel = null)
    {
        var contextError = ValidateContext(item, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (item.Status is not (WorkItemStatus.Ready or WorkItemStatus.Rejected)
            || item.CurrentExecutionId.HasValue)
            return Error.Validation("Execution requires a ready or rejected item without an active execution or pending review.")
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

        var executionId = new WorkExecutionId(GuidFactory.New());
        var createResult = legacyExecutor is null
            ? WorkExecution.New(executionId, item.Id, context.Attribution!, item.AttemptCount + 1,
                provider, model, 1, context.Now, null, null, null, null, requestedModel: requestedModel)
            : WorkExecution.New(executionId, item.Id, legacyExecutor.Id, legacyExecutor.Kind,
                item.AttemptCount + 1, provider, model, 1, context.Now, null, null, null);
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
        this WorkItem item, WorkExecution execution,
        WorkExecutionOutcome outcome, string summary, MutationContext context, string? actualModel = null,
        bool modelMismatch = false)
    {
        if (context?.Attribution is null)
            return Error.Validation("Caller attribution is required.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        return CompleteCore(item, execution, outcome, summary, context, actualModel, modelMismatch);
    }

    public static Result<(WorkItem, WorkExecution, Event[])> CompleteExecution(
        this WorkItem item, WorkExecution execution, WorkActor executor,
        WorkExecutionOutcome outcome, string summary, MutationContext context)
    {
        var contextError = ValidateLegacyExecutor(executor, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (execution is null || execution.LegacyExecutorId != executor.Id || execution.LegacyExecutorKind != executor.Kind)
            return Error.Validation("Only the owning executor can complete an execution.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        return CompleteCore(item, execution, outcome, summary, context);
    }

    private static Result<(WorkItem, WorkExecution, Event[])> CompleteCore(
        WorkItem item, WorkExecution execution, WorkExecutionOutcome outcome, string summary, MutationContext context,
        string? actualModel = null, bool modelMismatch = false)
    {
        var contextError = ValidateContext(item, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (!IsCurrentAttempt(item, execution))
            return Error.Validation("The execution must match the item's current attempt.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        var executionResult = execution.PrepareCompletion(outcome, summary, context.Now,
            context.Attribution ?? CallerAttribution.UnknownLegacy(), actualModel);
        if (!executionResult.IsSuccessGetValue(out var preparedExecution))
            return executionResult.Error.ToFailureResult<(WorkItem, WorkExecution, Event[])>();
        if (modelMismatch && (execution.RequestedModel is null
            || string.IsNullOrWhiteSpace(preparedExecution.Model)
            || string.Equals(preparedExecution.Model.Trim(), "unknown", StringComparison.OrdinalIgnoreCase)))
            return Error.Validation("A model mismatch requires a routed execution and a known actual model.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        if (modelMismatch && string.Equals(execution.RequestedModel, preparedExecution.Model, StringComparison.Ordinal))
            return Error.Validation("The requested and actual models match.")
                .ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        var itemResult = item.PrepareState(item.CurrentState with
        {
            Status = modelMismatch ? WorkItemStatus.Blocked : WorkItemStatus.AwaitingReview,
            UpdatedAt = context.Now
        });
        if (!itemResult.IsSuccessGetValue(out var preparedItem))
            return itemResult.Error.ToFailureResult<(WorkItem, WorkExecution, Event[])>();

        // Both changes are validated before either aggregate changes.
        execution.ApplyPreparedState(preparedExecution);
        item.ApplyPreparedState(preparedItem);
        Event[] events = [
            new WorkExecutionCompleted(execution, context),
            new WorkItemExecutionCompleted(item, execution, context)
        ];
        return (item, execution, events).ToResult();
    }

    public static Result<Event[]> RecoverModelMismatch(
        this WorkItem item, WorkExecution execution, bool restoreReview, MutationContext context)
    {
        var contextError = ValidateContext(item, context);
        if (contextError is not null)
            return contextError.ToFailureResult<Event[]>();
        if (context.Attribution is not { Kind: AttributionKind.Human, Source: AttributionSource.Caller })
            return Error.Validation("Model mismatch recovery requires human caller attribution.")
                .ToFailureResult<Event[]>();
        if (item.Status != WorkItemStatus.Blocked || !MatchesAttempt(item, execution) || !execution.IsCompleted
            || execution.RequestedModel is null)
            return Error.Validation("The execution must match the item's blocked model mismatch.")
                .ToFailureResult<Event[]>();

        var recovery = item.PrepareState(item.CurrentState with
        {
            Status = restoreReview ? WorkItemStatus.AwaitingReview : WorkItemStatus.Ready,
            CurrentExecutionId = restoreReview ? execution.Id : null,
            UpdatedAt = context.Now
        });
        if (!recovery.IsSuccessGetValue(out var prepared))
            return recovery.Error.ToFailureResult<Event[]>();

        item.ApplyPreparedState(prepared);
        Event[] events = [new WorkItemModelMismatchRecovered(item, execution, context)];
        return events.ToResult();
    }

    public static Result<Event[]> RecordExecutionModel(
        this WorkItem item, WorkExecution execution, string actualModel, MutationContext context)
    {
        var contextError = ValidateContext(item, context);
        if (contextError is not null)
            return contextError.ToFailureResult<Event[]>();
        if (context.Attribution is null)
            return Error.Validation("Caller attribution is required.").ToFailureResult<Event[]>();
        if (!IsCurrentAttempt(item, execution))
            return Error.Validation("The execution must match the item's current attempt.").ToFailureResult<Event[]>();
        if (actualModel is null)
            return Error.Validation("An actual model is required.").ToFailureResult<Event[]>();
        var evidence = execution.PrepareActualModel(actualModel);
        if (!evidence.IsSuccessGetValue(out var prepared))
            return evidence.Error.ToFailureResult<Event[]>();
        if (execution.Model == prepared.Model)
            return Array.Empty<Event>().ToResult();

        execution.ApplyPreparedState(prepared);
        Event[] events = [new WorkExecutionModelRecorded(execution, context)];
        return events.ToResult();
    }

    private static bool IsCurrentAttempt(WorkItem item, WorkExecution execution) =>
        item.Status == WorkItemStatus.InProgress && MatchesAttempt(item, execution);

    private static bool MatchesAttempt(WorkItem item, WorkExecution execution) =>
        execution is not null && execution.WorkItemId == item.Id
        && item.CurrentExecutionId == execution.Id && item.AttemptCount == execution.AttemptNumber;

    private static ValidationError? ValidateLegacyExecutor(WorkActor? executor, MutationContext? context)
    {
        if (context?.Attribution is not null)
            return Error.Validation("Use the caller-attributed operation without an executor.");
        var contextError = WorkActorMutations.ValidateContext(context);
        if (contextError is not null)
            return contextError;
        if (executor is null)
            return Error.Validation("An executor is required.");
        if (executor.Id != context!.ActorId)
            return Error.Validation("The executor must match the mutation actor.");
        return null;
    }

    private static ValidationError? ValidateContext(WorkItem? item, MutationContext? context)
    {
        if (item is null || context is null)
            return Error.Validation("A work item and mutation context are required.");
        if (context.Now == default)
            return Error.Validation("The mutation time must not be default.");
        if (context.Now < (item.UpdatedAt ?? item.CreatedAt))
            return Error.Validation("The mutation time must not precede the latest item change.");
        return null;
    }
}
