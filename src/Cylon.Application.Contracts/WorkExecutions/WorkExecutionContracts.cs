using Cylon.Application.Contracts;
using Xin.Libs.Framework;

namespace Cylon.Application.Contracts.WorkExecutions;

public sealed record WorkExecutionIdResponse(Guid Id);

/// <summary>
/// Starts an attempt with caller attribution and supplied provider/model snapshots, without actor or profile lookup.
/// </summary>
public sealed record StartWorkExecutionCommand(
    Guid WorkItemId, string? Provider, string? Model, MutationContext Context, int? ExpectedVersion = null,
    string? RequestedModel = null) : ICommand<WorkExecutionIdResponse>;

/// <summary>
/// Completes the current attempt with a separate caller claim, which can differ from its start attribution.
/// </summary>
public sealed record CompleteWorkExecutionCommand(
    Guid WorkItemId, Guid ExecutionId, WorkExecutionOutcome Outcome,
    string Summary, MutationContext Context, int? ExpectedVersion = null, string? ActualModel = null,
    bool ModelMismatch = false)
    : ICommand<WorkExecutionIdResponse>;

public sealed record RecoverWorkExecutionModelMismatchCommand(
    Guid WorkItemId, Guid ExecutionId, ModelMismatchRecoveryDecision Decision, MutationContext Context, int ExpectedVersion)
    : ICommand<WorkExecutionIdResponse>;

public enum ModelMismatchRecoveryDecision
{
    Retry = 10,
    Review = 20
}

public sealed record RecordWorkExecutionModelCommand(
    Guid WorkItemId, Guid ExecutionId, string ActualModel, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<WorkExecutionIdResponse>;

public sealed record GetWorkExecutionHistoryQuery(Guid WorkItemId) : IQuery<WorkExecutionReadModel[]>;

public sealed record WorkExecutionReadModel(
    Guid Id,
    Guid WorkItemId,
    Guid? ExecutorId,
    Cylon.Application.Contracts.WorkActors.WorkActorKind? ExecutorKind,
    int AttemptNumber,
    string? Provider,
    string? Model,
    int Version,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    WorkExecutionOutcome? Outcome,
    string? Summary,
    CallerAttribution StartAttribution,
    CallerAttribution? CompletionAttribution = null,
    string? RequestedModel = null);

public enum WorkExecutionOutcome
{
    Succeeded = 10,
    Failed = 20,
    Abandoned = 30
}
