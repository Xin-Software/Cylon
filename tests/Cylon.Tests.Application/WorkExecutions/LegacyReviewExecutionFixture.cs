using Cylon.Application;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.WorkExecutions;

// Review migration is separate. Its existing tests still need historical executor snapshots.
internal sealed class LegacyReviewExecutionFixture(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkExecution, WorkExecutionId> executions,
    IEventSink events) :
    ICommandHandler<StartWorkExecutionCommand, WorkExecutionIdResponse>,
    ICommandHandler<CompleteWorkExecutionCommand, WorkExecutionIdResponse>
{
    public async Task<Result<WorkExecutionIdResponse>> HandleAsync(
        StartWorkExecutionCommand command, CancellationToken cancellationToken = default)
    {
        var itemResult = await items.LoadAsync(new(command.WorkItemId), cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var actorResult = await actors.LoadAsync(new(command.Context.ActorId), cancellationToken);
        if (!actorResult.IsSuccessGetValue(out var actor))
            return actorResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var dependencies = new List<WorkItem>();
        foreach (var id in item.Dependencies)
        {
            var dependency = await items.LoadAsync(id, cancellationToken);
            if (!dependency.IsSuccessGetValue(out var loaded))
                return dependency.Error.ToFailureResult<WorkExecutionIdResponse>();
            dependencies.Add(loaded);
        }
        var start = item.StartExecution(actor, dependencies, command.Provider, command.Model, command.Context.ToDomain());
        if (!start.IsSuccessGetValue(out var started))
            return start.Error.ToFailureResult<WorkExecutionIdResponse>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkExecutionIdResponse>();
        var added = executions.Add(started.Item2);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkExecutionIdResponse>();
        events.AddRange(started.Item3);
        return new WorkExecutionIdResponse(started.Item2.Id.Value).ToResult();
    }

    public async Task<Result<WorkExecutionIdResponse>> HandleAsync(
        CompleteWorkExecutionCommand command, CancellationToken cancellationToken = default)
    {
        var itemResult = await items.LoadAsync(new(command.WorkItemId), cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var actorResult = await actors.LoadAsync(new(command.Context.ActorId), cancellationToken);
        if (!actorResult.IsSuccessGetValue(out var actor))
            return actorResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var executionResult = await executions.LoadAsync(new(command.ExecutionId), cancellationToken);
        if (!executionResult.IsSuccessGetValue(out var execution))
            return executionResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var completion = item.CompleteExecution(
            execution, actor, command.Outcome.ToDomain(), command.Summary, command.Context.ToDomain());
        if (!completion.IsSuccessGetValue(out var completed))
            return completion.Error.ToFailureResult<WorkExecutionIdResponse>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkExecutionIdResponse>();
        var savedExecution = await executions.SaveAsync(execution, cancellationToken);
        if (savedExecution.IsFailure)
            return savedExecution.Error.ToFailureResult<WorkExecutionIdResponse>();
        events.AddRange(completed.Item3);
        return new WorkExecutionIdResponse(execution.Id.Value).ToResult();
    }
}
