using Cylon.Domain;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkExecutions;

public sealed record CompleteWorkExecutionCommand(
    WorkItemId WorkItemId, WorkExecutionId ExecutionId, WorkExecutionOutcome Outcome,
    string Summary, MutationContext Context) : ICommand<WorkExecutionId>;
