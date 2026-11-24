using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;

namespace Cylon.Domain.WorkExecutions;

public sealed record WorkExecutionStarted : WorkDomainEvent
{
    public WorkExecutionStarted(WorkExecution execution, MutationContext context)
        : base(execution.Id.Value, nameof(WorkExecution), context, execution.Version)
    {
        WorkItemId = execution.WorkItemId;
        ExecutorId = execution.LegacyExecutorId;
        ExecutorKind = execution.LegacyExecutorKind;
        StartAttribution = execution.StartAttribution;
        AttemptNumber = execution.AttemptNumber;
        Provider = execution.Provider;
        Model = execution.Model;
        RequestedModel = execution.RequestedModel;
        StartedAt = execution.StartedAt;
    }

    public WorkItemId WorkItemId { get; }
    public WorkActorId? ExecutorId { get; }
    public WorkActorKind? ExecutorKind { get; }
    public CallerAttribution StartAttribution { get; }
    public int AttemptNumber { get; }
    public string? Provider { get; }
    public string? Model { get; }
    public string? RequestedModel { get; }
    public DateTimeOffset StartedAt { get; }
}

public sealed record WorkExecutionCompleted : WorkDomainEvent
{
    public WorkExecutionCompleted(WorkExecution execution, MutationContext context)
        : base(execution.Id.Value, nameof(WorkExecution), context, execution.Version)
    {
        WorkItemId = execution.WorkItemId;
        ExecutorId = execution.LegacyExecutorId;
        ExecutorKind = execution.LegacyExecutorKind;
        StartAttribution = execution.StartAttribution;
        CompletionAttribution = execution.CompletionAttribution!;
        AttemptNumber = execution.AttemptNumber;
        Provider = execution.Provider;
        Model = execution.Model;
        RequestedModel = execution.RequestedModel;
        StartedAt = execution.StartedAt;
        CompletedAt = execution.CompletedAt!.Value;
        Outcome = execution.Outcome!.Value;
        Summary = execution.Summary!;
    }

    public WorkItemId WorkItemId { get; }
    public WorkActorId? ExecutorId { get; }
    public WorkActorKind? ExecutorKind { get; }
    public CallerAttribution StartAttribution { get; }
    public CallerAttribution CompletionAttribution { get; }
    public int AttemptNumber { get; }
    public string? Provider { get; }
    public string? Model { get; }
    public string? RequestedModel { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset CompletedAt { get; }
    public WorkExecutionOutcome Outcome { get; }
    public string Summary { get; }
}

public sealed record WorkExecutionModelRecorded : WorkDomainEvent
{
    public WorkExecutionModelRecorded(WorkExecution execution, MutationContext context)
        : base(execution.Id.Value, nameof(WorkExecution), context, execution.Version)
    {
        WorkItemId = execution.WorkItemId;
        RequestedModel = execution.RequestedModel!;
        Model = execution.Model!;
    }

    public WorkItemId WorkItemId { get; }
    public string RequestedModel { get; }
    public string Model { get; }
}
