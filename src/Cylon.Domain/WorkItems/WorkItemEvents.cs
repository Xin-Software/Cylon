using Cylon.Domain;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;

namespace Cylon.Domain.WorkItems;

public sealed record WorkItemCreated : WorkDomainEvent
{
    private readonly WorkItemId[] _dependencies;
    private readonly VerificationCriterion[] _verificationCriteria;

    public WorkItemCreated(WorkItem workItem, MutationContext context)
        : base(workItem.Id.Value, nameof(WorkItem), context, workItem.Version)
    {
        ParentId = workItem.ParentId;
        PlanId = workItem.PlanId;
        Title = workItem.Title;
        Description = workItem.Description;
        Status = workItem.Status;
        Kind = workItem.Kind;
        Difficulty = workItem.Difficulty;
        _dependencies = workItem.Dependencies;
        _verificationCriteria = workItem.VerificationCriteria;
        CreatedAt = workItem.CreatedAt;
        UpdatedAt = workItem.UpdatedAt;
        CurrentExecutionId = workItem.CurrentExecutionId;
        AttemptCount = workItem.AttemptCount;
    }

    public WorkItemId? ParentId { get; }
    public PlanId? PlanId { get; }
    public string Title { get; }
    public string Description { get; }
    public WorkItemStatus Status { get; }
    public WorkItemKind Kind { get; }
    public WorkItemDifficulty? Difficulty { get; }
    public WorkItemId[] Dependencies => _dependencies.ToArray();
    public VerificationCriterion[] VerificationCriteria => _verificationCriteria.ToArray();
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? UpdatedAt { get; }
    public WorkExecutionId? CurrentExecutionId { get; }
    public int AttemptCount { get; }
}

public sealed record WorkItemDecomposed : WorkDomainEvent
{
    private readonly WorkItemCreated[] _children;

    public WorkItemDecomposed(WorkItem parent, WorkItem[] children, MutationContext context)
        : base(parent.Id.Value, nameof(WorkItem), context, parent.Version)
    {
        ParentId = parent.ParentId;
        Title = parent.Title;
        Description = parent.Description;
        Status = parent.Status;
        _children = children.Select(child => new WorkItemCreated(child, context)).ToArray();
    }

    public WorkItemId? ParentId { get; }
    public string Title { get; }
    public string Description { get; }
    public WorkItemStatus Status { get; }
    public WorkItemCreated[] Children => _children.ToArray();
}

public sealed record WorkItemExecutionStarted : WorkDomainEvent
{
    public WorkItemExecutionStarted(
        WorkItem item, WorkExecution execution, WorkItemStatus oldStatus, MutationContext context)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        ExecutionId = execution.Id;
        ExecutorId = execution.LegacyExecutorId;
        AttemptNumber = execution.AttemptNumber;
        OldStatus = oldStatus;
    }

    public WorkExecutionId ExecutionId { get; }
    public WorkActorId? ExecutorId { get; }
    public int AttemptNumber { get; }
    public WorkItemStatus OldStatus { get; }
    public WorkItemStatus NewStatus => WorkItemStatus.InProgress;
}

public sealed record WorkItemExecutionCompleted : WorkDomainEvent
{
    public WorkItemExecutionCompleted(WorkItem item, WorkExecution execution, MutationContext context)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        ExecutionId = execution.Id;
        ExecutorId = execution.LegacyExecutorId;
        AttemptNumber = execution.AttemptNumber;
        Outcome = execution.Outcome!.Value;
        Summary = execution.Summary!;
        NewStatus = item.Status;
    }

    public WorkExecutionId ExecutionId { get; }
    public WorkActorId? ExecutorId { get; }
    public int AttemptNumber { get; }
    public WorkExecutionOutcome Outcome { get; }
    public string Summary { get; }
    public WorkItemStatus OldStatus => WorkItemStatus.InProgress;
    public WorkItemStatus NewStatus { get; }
    public bool ModelMismatch => NewStatus == WorkItemStatus.Blocked;
}

public sealed record WorkItemModelMismatchRecovered : WorkDomainEvent
{
    public WorkItemModelMismatchRecovered(WorkItem item, WorkExecution execution, MutationContext context)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        ExecutionId = execution.Id;
        NewStatus = item.Status;
    }

    public WorkExecutionId ExecutionId { get; }
    public WorkItemStatus OldStatus => WorkItemStatus.Blocked;
    public WorkItemStatus NewStatus { get; }
    public string Decision => NewStatus == WorkItemStatus.Ready ? "retry" : "review";
}

public sealed record WorkItemTitleChanged : WorkDomainEvent
{
    public WorkItemTitleChanged(WorkItem item, MutationContext context, string oldTitle, string newTitle)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldTitle = oldTitle;
        NewTitle = newTitle;
    }

    public string OldTitle { get; }
    public string NewTitle { get; }
}

public sealed record WorkItemDescriptionChanged : WorkDomainEvent
{
    public WorkItemDescriptionChanged(
        WorkItem item, MutationContext context, string oldDescription, string newDescription)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldDescription = oldDescription;
        NewDescription = newDescription;
    }

    public string OldDescription { get; }
    public string NewDescription { get; }
}

public sealed record WorkItemStatusChanged : WorkDomainEvent
{
    public WorkItemStatusChanged(
        WorkItem item, MutationContext context, WorkItemStatus oldStatus, WorkItemStatus newStatus)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldStatus = oldStatus;
        NewStatus = newStatus;
    }

    public WorkItemStatus OldStatus { get; }
    public WorkItemStatus NewStatus { get; }
}

public sealed record WorkItemMarkedReady : WorkDomainEvent
{
    public WorkItemMarkedReady(WorkItem item, MutationContext context, WorkItemStatus oldStatus)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldStatus = oldStatus;
        NewStatus = WorkItemStatus.Ready;
    }

    public WorkItemStatus OldStatus { get; }
    public WorkItemStatus NewStatus { get; }
}

public sealed record WorkItemBlocked : WorkDomainEvent
{
    public WorkItemBlocked(WorkItem item, MutationContext context, WorkItemStatus oldStatus, string reason)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldStatus = oldStatus;
        NewStatus = WorkItemStatus.Blocked;
        Reason = reason;
    }

    public WorkItemStatus OldStatus { get; }
    public WorkItemStatus NewStatus { get; }
    public string Reason { get; }
}

public sealed record WorkItemRoutingBlocked : WorkDomainEvent
{
    public WorkItemRoutingBlocked(
        WorkItem item, MutationContext context, WorkItemStatus oldStatus,
        string requestedModel, string harness, string reason)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldStatus = oldStatus;
        NewStatus = WorkItemStatus.Blocked;
        RequestedModel = requestedModel;
        Harness = harness;
        Reason = reason;
    }

    public WorkItemStatus OldStatus { get; }
    public WorkItemStatus NewStatus { get; }
    public string RequestedModel { get; }
    public string Harness { get; }
    public string Reason { get; }
}

public sealed record WorkItemUnblocked : WorkDomainEvent
{
    public WorkItemUnblocked(WorkItem item, MutationContext context, WorkItemStatus oldStatus)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldStatus = oldStatus;
        NewStatus = WorkItemStatus.Ready;
    }

    public WorkItemStatus OldStatus { get; }
    public WorkItemStatus NewStatus { get; }
}

public sealed record WorkItemCancelled : WorkDomainEvent
{
    public WorkItemCancelled(WorkItem item, MutationContext context, WorkItemStatus oldStatus, string reason)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldStatus = oldStatus;
        NewStatus = WorkItemStatus.Cancelled;
        Reason = reason;
    }

    public WorkItemStatus OldStatus { get; }
    public WorkItemStatus NewStatus { get; }
    public string Reason { get; }
}

public sealed record WorkItemKindChanged : WorkDomainEvent
{
    public WorkItemKindChanged(WorkItem item, MutationContext context, WorkItemKind oldKind, WorkItemKind newKind)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        OldKind = oldKind;
        NewKind = newKind;
    }

    public WorkItemKind OldKind { get; }
    public WorkItemKind NewKind { get; }
}

public sealed record WorkItemDependenciesChanged : WorkDomainEvent
{
    private readonly WorkItemId[] _oldDependencies;
    private readonly WorkItemId[] _newDependencies;

    public WorkItemDependenciesChanged(
        WorkItem item, MutationContext context, WorkItemId[] oldDependencies, WorkItemId[] newDependencies)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        _oldDependencies = oldDependencies.ToArray();
        _newDependencies = newDependencies.ToArray();
    }

    public WorkItemId[] OldDependencies => _oldDependencies.ToArray();
    public WorkItemId[] NewDependencies => _newDependencies.ToArray();
}

public sealed record WorkItemDifficultySet : WorkDomainEvent
{
    public WorkItemDifficulty Difficulty { get; }

    public WorkItemDifficultySet(WorkItem workItem, MutationContext context, WorkItemDifficulty difficulty)
        : base(workItem.Id.Value, nameof(WorkItem), context, workItem.Version)
    {
        Difficulty = difficulty;
    }
}

public sealed record WorkItemVerificationCriteriaChanged : WorkDomainEvent
{
    private readonly VerificationCriterion[] _oldVerificationCriteria;
    private readonly VerificationCriterion[] _newVerificationCriteria;

    public WorkItemVerificationCriteriaChanged(
        WorkItem item,
        MutationContext context,
        VerificationCriterion[] oldVerificationCriteria,
        VerificationCriterion[] newVerificationCriteria)
        : base(item.Id.Value, nameof(WorkItem), context, item.Version)
    {
        _oldVerificationCriteria = oldVerificationCriteria.ToArray();
        _newVerificationCriteria = newVerificationCriteria.ToArray();
    }

    public VerificationCriterion[] OldVerificationCriteria => _oldVerificationCriteria.ToArray();
    public VerificationCriterion[] NewVerificationCriteria => _newVerificationCriteria.ToArray();
}