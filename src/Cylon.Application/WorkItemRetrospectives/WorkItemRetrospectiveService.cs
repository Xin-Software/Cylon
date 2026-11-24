using Cylon.Application.Contracts.WorkItemRetrospectives;
using Cylon.Application.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Application.Contracts.WorkItems;
using System.Text.Json;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using CallerAttribution = Cylon.Application.Contracts.CallerAttribution;

namespace Cylon.Application.WorkItemRetrospectives;

public sealed class WorkItemRetrospectiveService(
    IStore<WorkItem, WorkItemId> items,
    IWorkItemRetrospectiveStore retrospectives,
    IWorkExecutionReadStore executions,
    IUnitOfWork unitOfWork,
    TimeProvider clock)
{
    public async Task<Result<WorkItemRetrospective>> ReadAsync(Guid workItemId, CancellationToken cancellationToken)
    {
        var record = await retrospectives.ReadAsync(workItemId, cancellationToken);
        if (record is null)
            return Error.NotFound("Work item retrospective", workItemId.ToString())
                .ToFailureResult<WorkItemRetrospective>();

        return record.ToResult();
    }

    public Task<Result<WorkItemRetrospective>> StartAsync(Guid workItemId, string[]? selectionReasons,
        CallerAttribution attribution, CancellationToken cancellationToken)
    {
        if (selectionReasons is not { Length: > 0 }
            || selectionReasons.Any(reason => reason is not ("attemptCount" or "executionDuration" or "sample"))
            || selectionReasons.Distinct().Count() != selectionReasons.Length
            || (selectionReasons.Contains("sample") && selectionReasons.Length != 1))
            return Task.FromResult(Error.Validation("Valid selection reasons are required.")
                .ToFailureResult<WorkItemRetrospective>());

        return unitOfWork.ExecuteAsync(async token =>
        {
            var loaded = await items.LoadAsync(new WorkItemId(workItemId), token);
            if (!loaded.IsSuccessGetValue(out var item))
                return loaded.Error.ToFailureResult<WorkItemRetrospective>();
            if (item.Status != Cylon.Domain.WorkItems.WorkItemStatus.Done)
                return Conflict("The work item must be Done before a retrospective can start.");
            if (await retrospectives.ReadAsync(workItemId, token) is not null)
                return Conflict("A work item retrospective has already started.");

            var eligibility = await new GetRetrospectiveEligibilityHandler(items, executions)
                .HandleAsync(new GetRetrospectiveEligibilityQuery(workItemId), token);
            if (!eligibility.IsSuccessGetValue(out var selection))
                return eligibility.Error.ToFailureResult<WorkItemRetrospective>();
            if (!selection.Selected)
                return Conflict("The work item is not selected for a retrospective.");

            var reasons = selection.Reasons.Select(reason => JsonNamingPolicy.CamelCase.ConvertName(reason.ToString())).ToArray();
            var record = new WorkItemRetrospective(workItemId, RetrospectiveStatus.Active, clock.GetUtcNow(),
                null, reasons, null, attribution, null);
            await retrospectives.AddAsync(record, token);
            return record.ToResult();
        }, cancellationToken);
    }

    public Task<Result<WorkItemRetrospective>> CompleteAsync(Guid workItemId, RetrospectiveReport? report,
        CallerAttribution attribution, CancellationToken cancellationToken)
    {
        if (report?.Criteria is null || report.MissingEvidence is null
            || report.Criteria.Any(result => result is null || !Enum.IsDefined(result.Criterion)
                || !Enum.IsDefined(result.Rating) || string.IsNullOrWhiteSpace(result.Explanation)
                || result.EvidenceReferences is null || result.EvidenceReferences.Any(string.IsNullOrWhiteSpace))
            || !report.Criteria.Select(result => result.Criterion).Order()
                .SequenceEqual(Enum.GetValues<RetrospectiveCriterion>())
            || report.MissingEvidence.Any(gap => gap is null || gap.ExecutionId == Guid.Empty
                || string.IsNullOrWhiteSpace(gap.Description)))
            return Task.FromResult(Error.Validation("A complete retrospective report is required.")
                .ToFailureResult<WorkItemRetrospective>());

        return EndAsync(workItemId, report, attribution, cancellationToken);
    }

    public Task<Result<WorkItemRetrospective>> FailAsync(Guid workItemId, CallerAttribution attribution,
        CancellationToken cancellationToken) =>
        EndAsync(workItemId, null, attribution, cancellationToken);

    private Task<Result<WorkItemRetrospective>> EndAsync(Guid workItemId, RetrospectiveReport? report,
        CallerAttribution attribution, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async token =>
        {
            var read = await ReadAsync(workItemId, token);
            if (!read.IsSuccessGetValue(out var active))
                return read.Error.ToFailureResult<WorkItemRetrospective>();
            if (active.Status != RetrospectiveStatus.Active)
                return Conflict("The work item retrospective has already ended.");

            if (report?.MissingEvidence is { Length: > 0 } gaps)
            {
                var history = await executions.ReadForWorkItemAsync(workItemId, token);
                if (!history.IsSuccessGetValue(out var attempts))
                    return history.Error.ToFailureResult<WorkItemRetrospective>();

                var attemptIds = attempts.Select(attempt => attempt.Id).ToHashSet();
                if (gaps.Any(gap => !attemptIds.Contains(gap.ExecutionId)))
                    return Error.Validation("Missing evidence must refer to an execution of this work item.")
                        .ToFailureResult<WorkItemRetrospective>();
            }

            var endedAt = clock.GetUtcNow();
            if (endedAt < active.StartedAt)
                return Conflict("The end time cannot precede the start time.");

            var ended = active with
            {
                Status = report is null ? RetrospectiveStatus.Failed : RetrospectiveStatus.Completed,
                EndedAt = endedAt,
                Report = report,
                EndAttribution = attribution
            };
            await retrospectives.SaveAsync(ended, token);
            return ended.ToResult();
        }, cancellationToken);

    private static Result<WorkItemRetrospective> Conflict(string message) =>
        new BusinessRuleViolationError(message).ToFailureResult<WorkItemRetrospective>();
}
