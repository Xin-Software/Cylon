using Cylon.Domain.WorkItems;

namespace Cylon.Application.WorkItems;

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
    int AttemptCount
);
