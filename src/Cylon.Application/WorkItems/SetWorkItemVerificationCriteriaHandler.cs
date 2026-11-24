using Cylon.Application.Contracts.WorkItems;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class SetWorkItemVerificationCriteriaHandler(IStore<WorkItem, WorkItemId> items, IEventSink eventSink)
    : ICommandHandler<SetWorkItemVerificationCriteriaCommand, WorkItemIdResponse>
{
    public async Task<Result<WorkItemIdResponse>> HandleAsync(
        SetWorkItemVerificationCriteriaCommand command, CancellationToken cancellationToken = default)
    {
        if (command.VerificationCriteria is null)
            return Error.Validation("Verification criteria are required.").ToFailureResult<WorkItemIdResponse>();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkItemIdResponse>();
        var loaded = await items.LoadAsync(new WorkItemId(command.WorkItemId), cancellationToken);
        if (!loaded.IsSuccessGetValue(out var item))
            return loaded.Error.ToFailureResult<WorkItemIdResponse>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkItemIdResponse>();
        var criteriaResult = command.VerificationCriteria.ToDomain();
        if (!criteriaResult.IsSuccessGetValue(out var criteria))
            return criteriaResult.Error.ToFailureResult<WorkItemIdResponse>();
        var result = item.SetVerificationCriteria(criteria, command.Context.ToDomain());
        if (!result.IsSuccessGetValue(out var changed))
            return result.Error.ToFailureResult<WorkItemIdResponse>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkItemIdResponse>();
        eventSink.AddRange(changed.Item2);
        return new WorkItemIdResponse(item.Id.Value).ToResult();
    }
}
