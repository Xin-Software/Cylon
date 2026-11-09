using Cylon.Application.Contracts;
using Xin.Libs.Framework;

namespace Cylon.Application.Contracts.WorkExecutions;

public sealed record WorkExecutionIdResponse(Guid Id);

public sealed record StartWorkExecutionCommand(
    Guid WorkItemId, string? Provider, string? Model, MutationContext Context)
    : ICommand<WorkExecutionIdResponse>;

public sealed record CompleteWorkExecutionCommand(
    Guid WorkItemId, Guid ExecutionId, WorkExecutionOutcome Outcome,
    string Summary, MutationContext Context) : ICommand<WorkExecutionIdResponse>;

public enum WorkExecutionOutcome
{
    Succeeded = 10,
    Failed = 20,
    Abandoned = 30
}
