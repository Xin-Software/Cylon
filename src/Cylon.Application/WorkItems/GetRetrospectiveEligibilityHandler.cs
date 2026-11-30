using System.Buffers.Binary;
using System.Security.Cryptography;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using WorkItemStatus = Cylon.Domain.WorkItems.WorkItemStatus;

namespace Cylon.Application.WorkItems;

public sealed class GetRetrospectiveEligibilityHandler(
    IStore<WorkItem, WorkItemId> items,
    IWorkExecutionReadStore executions)
    : IQueryHandler<GetRetrospectiveEligibilityQuery, RetrospectiveEligibilityResponse>
{
    private static readonly TimeSpan ExecutionDurationThreshold = TimeSpan.FromMinutes(30);
    private const int AttemptCountThreshold = 3;
    private const int SamplePercentage = 30;

    public async Task<Result<RetrospectiveEligibilityResponse>> HandleAsync(
        GetRetrospectiveEligibilityQuery query, CancellationToken cancellationToken = default)
    {
        var itemResult = await items.LoadAsync(new WorkItemId(query.WorkItemId), cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<RetrospectiveEligibilityResponse>();
        return await CalculateAsync(item, executions, cancellationToken);
    }

    public static async Task<Result<RetrospectiveEligibilityResponse>> CalculateAsync(
        WorkItem item, IWorkExecutionReadStore executions, CancellationToken cancellationToken)
    {
        if (item.Status != WorkItemStatus.Done)
            return new RetrospectiveEligibilityResponse(false, []).ToResult();

        var history = await executions.ReadForWorkItemAsync(item.Id.Value, cancellationToken);
        if (!history.IsSuccessGetValue(out var attempts))
            return history.Error.ToFailureResult<RetrospectiveEligibilityResponse>();

        var reasons = new List<RetrospectiveSelectionReason>();
        if (attempts.Length >= AttemptCountThreshold)
            reasons.Add(RetrospectiveSelectionReason.AttemptCount);
        if (attempts.Any(attempt => attempt.CompletedAt is { } completedAt
            && completedAt - attempt.StartedAt > ExecutionDurationThreshold))
            reasons.Add(RetrospectiveSelectionReason.ExecutionDuration);
        if (reasons.Count == 0 && IsInSample(item.Id.Value))
            reasons.Add(RetrospectiveSelectionReason.Sample);

        return new RetrospectiveEligibilityResponse(reasons.Count > 0, reasons.ToArray()).ToResult();
    }

    private static bool IsInSample(Guid workItemId)
    {
        Span<byte> idBytes = stackalloc byte[16];
        workItemId.TryWriteBytes(idBytes);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(idBytes, hash);
        return BinaryPrimitives.ReadUInt32BigEndian(hash) % 100 < SamplePercentage;
    }
}
