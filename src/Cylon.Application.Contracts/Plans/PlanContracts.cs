using Cylon.Application.Contracts;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;

namespace Cylon.Application.Contracts.Plans;

public sealed record PlanIdResponse(Guid Id);

public sealed record CreatePlanCommand(string Title, string Body, MutationContext Context)
    : ICommand<PlanIdResponse>;

public sealed record SetPlanTitleCommand(
    Guid PlanId, string Title, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record SetPlanBodyCommand(
    Guid PlanId, string Body, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record AddPlanChecklistItemCommand(
    Guid PlanId, Guid ItemId, string Text, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record EditPlanChecklistItemCommand(
    Guid PlanId, Guid ItemId, string Text, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record RemovePlanChecklistItemCommand(
    Guid PlanId, Guid ItemId, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record ReorderPlanChecklistCommand(
    Guid PlanId, Guid[] ItemIds, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record SetPlanChecklistItemCheckedCommand(
    Guid PlanId, Guid ItemId, bool IsChecked, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record AgreePlanCommand(
    Guid PlanId, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record WithdrawPlanAgreementCommand(
    Guid PlanId, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record ClosePlanCommand(
    Guid PlanId, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record AbandonPlanCommand(
    Guid PlanId, int ExpectedRevision, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<PlanIdResponse>;

public sealed record GetPlanQuery(Guid PlanId) : IQuery<PlanReadModel>;

public sealed record ListPlansQuery(int Page = 1, int PageSize = 25, PlanStatus? Status = null)
    : IQuery<PagedResponse<PlanReadModel>>;

public sealed record PlanChecklistItemReadModel(Guid Id, string Text, bool IsChecked);

public sealed record PlanReadModel(
    Guid Id,
    string Title,
    string Body,
    PlanChecklistItemReadModel[] Checklist,
    PlanStatus Status,
    int Version,
    int Revision,
    int? AgreedRevision,
    Guid? AgreedBy,
    DateTimeOffset? AgreedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    CallerAttribution? AgreementAttribution = null);

public enum PlanStatus
{
    Draft = 10,
    Agreed = 20,
    Closed = 80,
    Abandoned = 99
}
