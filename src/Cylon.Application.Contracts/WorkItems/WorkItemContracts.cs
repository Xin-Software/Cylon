using Cylon.Application.Contracts;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;

namespace Cylon.Application.Contracts.WorkItems;

public sealed record WorkItemIdResponse(Guid Id);

public sealed record WorkItemIdsResponse(Guid[] Ids);

public sealed record CreateWorkItemCommand(
    string Title,
    string Description,
    WorkItemKind Kind,
    MutationContext Context,
    Guid? PlanId = null,
    WorkItemDifficulty? Difficulty = null
) : ICommand<WorkItemIdResponse>;

public sealed record CancelWorkItemCommand(
    Guid WorkItemId, string Reason, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<WorkItemIdResponse>;

public sealed record BlockWorkItemRoutingCommand(
    Guid WorkItemId, string RequestedModel, string Harness, string Reason, MutationContext Context, int ExpectedVersion)
    : ICommand<WorkItemIdResponse>;

public sealed record UnblockWorkItemCommand(
    Guid WorkItemId, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<WorkItemIdResponse>;

public sealed record MarkWorkItemReadyCommand(
    Guid WorkItemId, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<WorkItemIdResponse>;

public sealed record SetWorkItemDependenciesCommand(
    Guid WorkItemId, Guid[] Dependencies, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<WorkItemIdResponse>;

public sealed record SetWorkItemDifficultyCommand(
    Guid WorkItemId, WorkItemDifficulty Difficulty, MutationContext Context, int ExpectedVersion)
    : ICommand<WorkItemIdResponse>;

public sealed record SetWorkItemVerificationCriteriaCommand(
    Guid WorkItemId, VerificationCriterion[] VerificationCriteria, MutationContext Context,
    int? ExpectedVersion = null) : ICommand<WorkItemIdResponse>;

public sealed record DecomposeWorkItemCommand(
    Guid WorkItemId, WorkItemChildSpecification[] Children, MutationContext Context, int? ExpectedVersion = null)
    : ICommand<WorkItemIdsResponse>;

public sealed record GetWorkItemQuery(Guid WorkItemId) : IQuery<WorkItemReadModel>;

public sealed record ListWorkItemsQuery(
    int Page = 1,
    int PageSize = 25,
    WorkItemStatus? Status = null,
    WorkItemKind? Kind = null,
    Guid? ParentId = null
) : IQuery<PagedResponse<WorkItemReadModel>>;

public sealed record VerificationCriterionReadModel(
    Guid Id,
    string Description,
    VerificationMethod VerificationMethod,
    string? VerificationHint
);

public sealed record WorkItemReadModel(
    Guid Id,
    Guid? ParentId,
    string Title,
    string Description,
    int Version,
    WorkItemStatus Status,
    WorkItemKind Kind,
    Guid[] Dependencies,
    VerificationCriterionReadModel[] VerificationCriteria,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    Guid? CurrentExecutionId,
    int AttemptCount,
    Guid? PlanId = null,
    WorkItemDifficulty? Difficulty = null
);

public sealed record VerificationCriterion
{
    public required Guid Id { get; init; }
    public required string Description { get; init; }
    public VerificationMethod VerificationMethod { get; init; }
    public string? VerificationHint { get; init; }
}

public sealed record WorkItemChildSpecification(
    Guid Id,
    Guid ParentId,
    string Title,
    string Description,
    WorkItemKind Kind,
    Guid[] Dependencies,
    VerificationCriterion[] VerificationCriteria,
    WorkItemDifficulty? Difficulty = null);

public enum WorkItemStatus
{
    Backlog = 10,
    Ready = 20,
    InProgress = 30,
    Blocked = 40,
    AwaitingReview = 50,
    Rejected = 70,
    Done = 80,
    Cancelled = 99
}

public enum WorkItemKind
{
    General = 10,
    Discovery = 20,
    Design = 30,
    Implementation = 40,
    Documentation = 50
}

public enum WorkItemDifficulty
{
    Low = 10,
    Medium = 20,
    High = 30,
    VeryHigh = 40
}

public enum VerificationMethod
{
    Manual = 10,
    Automated = 20,
    AgentReview = 30
}
