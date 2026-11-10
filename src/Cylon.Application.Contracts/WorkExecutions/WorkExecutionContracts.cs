using Cylon.Application.Contracts;
using Xin.Libs.Framework;

namespace Cylon.Application.Contracts.WorkExecutions;

public sealed record WorkExecutionIdResponse(Guid Id);

public sealed record StartWorkExecutionCommand(
    Guid WorkItemId, string? Provider, string? Model, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<WorkExecutionIdResponse>;

public sealed record CompleteWorkExecutionCommand(
    Guid WorkItemId, Guid ExecutionId, WorkExecutionOutcome Outcome,
    string Summary, MutationContext Context, int? ExpectedVersion = null) : ICommand<WorkExecutionIdResponse>;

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
    CallerAttribution? StartAttribution = null,
    CallerAttribution? CompletionAttribution = null);

public enum WorkExecutionOutcome
{
    Succeeded = 10,
    Failed = 20,
    Abandoned = 30
}
