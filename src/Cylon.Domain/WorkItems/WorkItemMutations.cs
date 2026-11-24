using Cylon.Domain;
using Cylon.Domain.Plans;

namespace Cylon.Domain.WorkItems;

public static class WorkItemMutations
{
    public static Result<(WorkItem, Event[])> Create(
        WorkItemId? parentId,
        string title,
        string description,
        WorkItemKind kind,
        IEnumerable<WorkItemId> dependencies,
        IEnumerable<VerificationCriterion> verificationCriteria,
        WorkItemDependencyGraph dependencyGraph,
        MutationContext context,
        PlanId? planId = null,
        WorkItemDifficulty? difficulty = null)
    {
        var contextError = ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();

        var difficultyError = ValidateCreationDifficulty(difficulty, context);
        if (difficultyError is not null)
            return difficultyError.ToFailureResult<(WorkItem, Event[])>();

        if (dependencyGraph is null)
            return Error.Validation("A dependency graph is required.")
                .ToFailureResult<(WorkItem, Event[])>();

        var createResult = WorkItem.New(
            id: new WorkItemId(GuidFactory.New()),
            parentId: parentId,
            title: title,
            description: description,
            version: 1,
            status: WorkItemStatus.Backlog,
            kind: kind,
            dependencies: dependencies.ToArray(),
            verificationCriteria: verificationCriteria.ToArray(),
            createdAt: context.Now,
            updatedAt: null,
            currentExecutionId: null,
            attemptCount: 0,
            planId: planId,
            difficulty: difficulty
        );

        if (!createResult.IsSuccessGetValue(out var workItem))
            return createResult.Error.ToFailureResult<(WorkItem, Event[])>();

        var graphResult = dependencyGraph.Validate(workItem.Id, workItem.Dependencies, workItem.PlanId);
        if (graphResult.IsFailure)
            return graphResult.Error.ToFailureResult<(WorkItem, Event[])>();

        Event[] events = [ new WorkItemCreated(workItem, context) ];

        return (workItem, events).ToResult();
    }

    public static Result<(WorkItem, Event[])> SetTitle(
        this WorkItem workItem, string title, MutationContext context)
    {
        var contextError = ValidateContentContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        var next = current with { Title = title };
        return CommitMutation(workItem, context, next, current.Title != title,
            () => new WorkItemTitleChanged(workItem, context, current.Title, title));
    }

    public static Result<(WorkItem, Event[])> SetDescription(
        this WorkItem workItem, string description, MutationContext context)
    {
        var contextError = ValidateContentContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        var next = current with { Description = description };
        return CommitMutation(workItem, context, next, current.Description != description,
            () => new WorkItemDescriptionChanged(workItem, context, current.Description, description));
    }

    public static Result<(WorkItem, Event[])> MarkReady(
        this WorkItem workItem, MutationContext context)
    {
        var contextError = ValidateContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        if (current.Status == WorkItemStatus.Ready)
            return (workItem, Array.Empty<Event>()).ToResult();
        if (current.Status != WorkItemStatus.Backlog)
            return Error.Validation($"Cannot mark a {current.Status} work item as ready.")
                .ToFailureResult<(WorkItem, Event[])>();

        return CommitMutation(workItem, context, current with { Status = WorkItemStatus.Ready }, true,
            () => new WorkItemMarkedReady(workItem, context, current.Status));
    }

    public static Result<(WorkItem, Event[])> Block(
        this WorkItem workItem, string reason, MutationContext context)
    {
        var contextError = ValidateContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();
        if (workItem.CurrentExecutionId.HasValue)
            return Error.Validation("Cannot block an item with an active execution or pending review.")
                .ToFailureResult<(WorkItem, Event[])>();
        if (string.IsNullOrWhiteSpace(reason))
            return Error.Validation("A reason is required.")
                .ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        if (current.Status == WorkItemStatus.Blocked)
            return (workItem, Array.Empty<Event>()).ToResult();
        if (current.Status != WorkItemStatus.InProgress)
            return Error.Validation($"Cannot block a {current.Status} work item.")
                .ToFailureResult<(WorkItem, Event[])>();

        return CommitMutation(workItem, context, current with { Status = WorkItemStatus.Blocked }, true,
            () => new WorkItemBlocked(workItem, context, current.Status, reason));
    }

    public static Result<(WorkItem, Event[])> BlockRouting(
        this WorkItem workItem, string requestedModel, string harness, string reason, MutationContext context)
    {
        var contextError = ValidateContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();
        if (string.IsNullOrWhiteSpace(requestedModel) || string.IsNullOrWhiteSpace(harness)
            || string.IsNullOrWhiteSpace(reason))
            return Error.Validation("A requested model, harness, and reason are required.")
                .ToFailureResult<(WorkItem, Event[])>();

        var oldStatus = workItem.Status;
        var committed = workItem.CommitRoutingBlock(context.Now);
        if (committed.IsFailure)
            return committed.Error.ToFailureResult<(WorkItem, Event[])>();

        Event[] events = [new WorkItemRoutingBlocked(workItem, context, oldStatus, requestedModel, harness, reason)];
        return (workItem, events).ToResult();
    }

    public static Result<(WorkItem, Event[])> Unblock(
        this WorkItem workItem, MutationContext context)
    {
        var contextError = ValidateContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();
        if (workItem.CurrentExecutionId.HasValue)
            return Error.Validation("Cannot unblock an item with an active execution or pending review.")
                .ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        if (current.Status == WorkItemStatus.Ready)
            return (workItem, Array.Empty<Event>()).ToResult();
        if (current.Status != WorkItemStatus.Blocked)
            return Error.Validation($"Cannot unblock a {current.Status} work item.")
                .ToFailureResult<(WorkItem, Event[])>();

        return CommitMutation(workItem, context, current with { Status = WorkItemStatus.Ready }, true,
            () => new WorkItemUnblocked(workItem, context, current.Status));
    }

    public static Result<(WorkItem, Event[])> Cancel(
        this WorkItem workItem, string reason, MutationContext context)
    {
        var contextError = ValidateContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();
        if (workItem.CurrentExecutionId.HasValue)
            return Error.Validation("Cannot cancel an item with an active execution or pending review.")
                .ToFailureResult<(WorkItem, Event[])>();
        if (string.IsNullOrWhiteSpace(reason))
            return Error.Validation("A reason is required.")
                .ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        return CommitMutation(workItem, context, current with { Status = WorkItemStatus.Cancelled }, true,
            () => new WorkItemCancelled(workItem, context, current.Status, reason));
    }

    internal static Result<(WorkItem, Event[])> TransitionStatus(
        this WorkItem workItem, WorkItemStatus status, MutationContext context)
    {
        var contextError = ValidateContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        if (current.Status != status && current.CurrentExecutionId.HasValue
            && (status == WorkItemStatus.Blocked || current.Status == WorkItemStatus.Blocked))
            return Error.Validation("A routing block with an execution requires an execution or recovery operation.")
                .ToFailureResult<(WorkItem, Event[])>();

        return CommitMutation(workItem, context, current with { Status = status }, current.Status != status,
            () => new WorkItemStatusChanged(workItem, context, current.Status, status));
    }

    public static Result<(WorkItem, Event[])> SetKind(
        this WorkItem workItem, WorkItemKind kind, MutationContext context)
    {
        var contextError = ValidateContentContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        var next = current with { Kind = kind };
        return CommitMutation(workItem, context, next, current.Kind != kind,
            () => new WorkItemKindChanged(workItem, context, current.Kind, kind));
    }

    public static Result<(WorkItem, Event[])> SetDependencies(
        this WorkItem workItem, IEnumerable<WorkItemId> dependencies,
        WorkItemHierarchySnapshot hierarchy, MutationContext context)
    {
        var contextError = ValidateContentContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();
        if (hierarchy is null)
            return Error.Validation("A complete hierarchy is required.")
                .ToFailureResult<(WorkItem, Event[])>();

        var proposed = dependencies.ToArray();
        var graphResult = hierarchy.ValidateDependencies(workItem, proposed);
        if (graphResult.IsFailure)
            return graphResult.Error.ToFailureResult<(WorkItem, Event[])>();
        var current = workItem.CurrentState;
        return CommitMutation(workItem, context, current with { Dependencies = proposed },
            !current.Dependencies.SequenceEqual(proposed),
            () => new WorkItemDependenciesChanged(workItem, context, current.Dependencies.ToArray(), proposed));
    }

    public static Result<(WorkItem, Event[])> SetDependencies(
        this WorkItem workItem, IEnumerable<WorkItemId> dependencies,
        WorkItemDependencyGraph dependencyGraph, MutationContext context)
    {
        var contextError = ValidateContentContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();

        if (dependencyGraph is null)
            return Error.Validation("A dependency graph is required.")
                .ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        var nextDependencies = dependencies.ToArray();
        var graphResult = dependencyGraph.Validate(workItem.Id, nextDependencies, workItem.PlanId);
        if (graphResult.IsFailure)
            return graphResult.Error.ToFailureResult<(WorkItem, Event[])>();

        var next = current with { Dependencies = nextDependencies };
        return CommitMutation(workItem, context, next,
            !current.Dependencies.SequenceEqual(nextDependencies),
            () => new WorkItemDependenciesChanged(workItem, context, current.Dependencies.ToArray(), nextDependencies));
    }

    public static Result<(WorkItem, Event[])> SetVerificationCriteria(
        this WorkItem workItem,
        IEnumerable<VerificationCriterion> verificationCriteria,
        MutationContext context)
    {
        var contextError = ValidateContentContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();

        var current = workItem.CurrentState;
        var nextCriteria = verificationCriteria.ToArray();
        var next = current with { VerificationCriteria = nextCriteria };
        return CommitMutation(workItem, context, next,
            !current.VerificationCriteria.SequenceEqual(nextCriteria),
            () => new WorkItemVerificationCriteriaChanged(
                workItem, context, current.VerificationCriteria.ToArray(), nextCriteria));
    }

    public static Result<(WorkItem, Event[])> SetDifficulty(
        this WorkItem workItem, WorkItemDifficulty difficulty, MutationContext context)
    {
        var contextError = ValidateContext(context, workItem);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, Event[])>();
        var current = workItem.CurrentState;
        if (current.Difficulty.HasValue)
            return Error.Business("The work item already has a difficulty rating.")
                .ToFailureResult<(WorkItem, Event[])>();

        return CommitMutation(workItem, context, current with { Difficulty = difficulty }, true,
            () => new WorkItemDifficultySet(workItem, context, difficulty));
    }

    private static Result<(WorkItem, Event[])> CommitMutation(
        WorkItem workItem,
        MutationContext context,
        WorkItem.State next,
        bool changed,
        Func<Event> createEvent)
    {
        if (!changed)
            return (workItem, Array.Empty<Event>()).ToResult();

        var commitResult = workItem.CommitState(next with { UpdatedAt = context.Now });

        if (commitResult.IsFailure)
            return commitResult.Error.ToFailureResult<(WorkItem, Event[])>();

        Event[] events = [ createEvent() ];
        return (workItem, events).ToResult();
    }

    internal static ValidationError? ValidateCreationDifficulty(
        WorkItemDifficulty? difficulty, MutationContext context) =>
        difficulty is null && context.Attribution?.Kind == AttributionKind.Agent
            ? Error.Validation("Agent-created work items require a difficulty rating.")
            : null;

    internal static ValidationError? ValidateContentContext(MutationContext? context, WorkItem? workItem)
    {
        var error = ValidateContext(context, workItem);
        if (error is not null)
            return error;
        if (workItem is null)
            return Error.Validation("A work item is required.");
        if (workItem.CurrentExecutionId.HasValue)
            return Error.Validation("Content cannot change during an execution or pending review.");
        return null;
    }

    private static ValidationError? ValidateContext(MutationContext? context, WorkItem? workItem = null)
    {
        if (context is null)
            return Error.Validation("A mutation context is required.");
        if (context.LegacyActorId is { Value: var actorId } && actorId == Guid.Empty)
            return Error.Validation("The mutation actor ID must not be empty.");
        if (context.LegacyActorId is null && context.Attribution is null)
            return Error.Validation("A legacy actor ID or caller attribution is required.");
        if (context.Now == default)
            return Error.Validation("The mutation time must not be default.");
        if (workItem is not null && context.Now < (workItem.UpdatedAt ?? workItem.CreatedAt))
            return Error.Validation("The mutation time must not precede the latest item change.");
        if (workItem?.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return Error.Validation($"Cannot edit a {workItem.Status} work item.");
        return null;
    }
}