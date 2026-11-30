using Cylon.Application.Contracts.Plans;
using Cylon.Api.WorkItems;

namespace Cylon.Api.Plans;

public sealed record PlanApiResponse(
    Guid Id,
    string Title,
    string Body,
    PlanChecklistItemApiResponse[] Checklist,
    PlanStatus Status,
    int Version,
    int Revision,
    int? AgreedRevision,
    Guid? AgreedBy,
    DateTimeOffset? AgreedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    Cylon.Application.Contracts.CallerAttribution? AgreementAttribution = null)
{
    public static PlanApiResponse From(PlanReadModel plan) =>
        new(plan.Id, plan.Title, plan.Body,
            plan.Checklist.Select(PlanChecklistItemApiResponse.From).ToArray(),
            plan.Status, plan.Version, plan.Revision, plan.AgreedRevision, plan.AgreedBy,
            plan.AgreedAt, plan.CreatedAt, plan.UpdatedAt, plan.AgreementAttribution);
}

public sealed record PlanChecklistItemApiResponse(Guid Id, string Text, bool IsChecked)
{
    public static PlanChecklistItemApiResponse From(PlanChecklistItemReadModel item) =>
        new(item.Id, item.Text, item.IsChecked);
}

public sealed record PlanIdApiResponse(Guid Id);

public sealed record PagedPlansApiResponse(
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    IReadOnlyList<PlanApiResponse> Items);
