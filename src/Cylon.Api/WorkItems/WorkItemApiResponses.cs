using Cylon.Application.Contracts.WorkItems;
using Microsoft.AspNetCore.Mvc;

namespace Cylon.Api.WorkItems;

public sealed record WorkItemApiResponse(
    Guid Id,
    Guid? ParentId,
    string Title,
    string Description,
    int Version,
    WorkItemStatus Status,
    WorkItemKind Kind,
    Guid[] Dependencies,
    VerificationCriterionApiResponse[] VerificationCriteria,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    Guid? CurrentExecutionId,
    int AttemptCount,
    Guid? PlanId = null,
    WorkItemDifficulty? Difficulty = null)
{
    public static WorkItemApiResponse From(WorkItemReadModel item) =>
        new(
            item.Id,
            item.ParentId,
            item.Title,
            item.Description,
            item.Version,
            item.Status,
            item.Kind,
            item.Dependencies.ToArray(),
            item.VerificationCriteria.Select(VerificationCriterionApiResponse.From).ToArray(),
            item.CreatedAt,
            item.UpdatedAt,
            item.CurrentExecutionId,
            item.AttemptCount,
            item.PlanId,
            item.Difficulty);
}

public sealed record VerificationCriterionApiResponse(
    Guid Id,
    string Description,
    VerificationMethod VerificationMethod,
    string? VerificationHint)
{
    public static VerificationCriterionApiResponse From(VerificationCriterionReadModel criterion) =>
        new(criterion.Id, criterion.Description, criterion.VerificationMethod, criterion.VerificationHint);
}

public sealed record PagedWorkItemsApiResponse(
    int Page,
    int PageSize,
    int TotalCount,
    int? UnfilteredTotalCount,
    int TotalPages,
    IReadOnlyList<WorkItemApiResponse> Items);

public sealed record WorkItemIdApiResponse(Guid Id);

public sealed record WorkItemIdsApiResponse(Guid[] Ids);

public sealed class ApiProblemDetails : ProblemDetails
{
    public required string Code { get; init; }
    public required string TraceId { get; init; }
}
