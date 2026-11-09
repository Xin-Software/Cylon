using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class SetWorkItemVerificationCriteriaHandler(IStore<WorkItem, WorkItemId> items, IEventSink eventSink)
    : ICommandHandler<SetWorkItemVerificationCriteriaCommand, WorkItemId>
{
    public async Task<Result<WorkItemId>> HandleAsync(
        SetWorkItemVerificationCriteriaCommand command, CancellationToken cancellationToken = default)
    {
        if (command.VerificationCriteria is null)
            return Error.Validation("Verification criteria are required.").ToFailureResult<WorkItemId>();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkItemId>();
        var loaded = await items.LoadAsync(command.WorkItemId, cancellationToken);
        if (!loaded.IsSuccessGetValue(out var item))
            return loaded.Error.ToFailureResult<WorkItemId>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkItemId>();
        var result = item.SetVerificationCriteria(command.VerificationCriteria, command.Context);
        if (!result.IsSuccessGetValue(out var changed))
            return result.Error.ToFailureResult<WorkItemId>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkItemId>();
        eventSink.AddRange(changed.Item2);
        return item.Id.ToResult();
    }
}
