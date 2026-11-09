using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;

namespace Cylon.Domain.WorkExecutions;

public sealed record WorkExecutionStarted : WorkDomainEvent
{
    public WorkExecutionStarted(WorkExecution execution, MutationContext context)
        : base(execution.Id.Value, nameof(WorkExecution), context.ActorId, execution.Version, context.Now)
    {
        WorkItemId = execution.WorkItemId;
        ExecutorId = execution.ExecutorId;
        ExecutorKind = execution.ExecutorKind;
        AttemptNumber = execution.AttemptNumber;
        Provider = execution.Provider;
        Model = execution.Model;
        StartedAt = execution.StartedAt;
    }

    public WorkItemId WorkItemId { get; }
    public WorkActorId ExecutorId { get; }
    public WorkActorKind ExecutorKind { get; }
    public int AttemptNumber { get; }
    public string? Provider { get; }
    public string? Model { get; }
    public DateTimeOffset StartedAt { get; }
}

public sealed record WorkExecutionCompleted : WorkDomainEvent
{
    public WorkExecutionCompleted(WorkExecution execution, MutationContext context)
        : base(execution.Id.Value, nameof(WorkExecution), context.ActorId, execution.Version, context.Now)
    {
        WorkItemId = execution.WorkItemId;
        ExecutorId = execution.ExecutorId;
        ExecutorKind = execution.ExecutorKind;
        AttemptNumber = execution.AttemptNumber;
        Provider = execution.Provider;
        Model = execution.Model;
        StartedAt = execution.StartedAt;
        CompletedAt = execution.CompletedAt!.Value;
        Outcome = execution.Outcome!.Value;
        Summary = execution.Summary!;
    }

    public WorkItemId WorkItemId { get; }
    public WorkActorId ExecutorId { get; }
    public WorkActorKind ExecutorKind { get; }
    public int AttemptNumber { get; }
    public string? Provider { get; }
    public string? Model { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset CompletedAt { get; }
    public WorkExecutionOutcome Outcome { get; }
    public string Summary { get; }
}
