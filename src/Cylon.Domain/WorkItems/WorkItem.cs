using FluentValidation;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkExecutions;

namespace Cylon.Domain.WorkItems;

/// <summary>
///  Represents a work item within the system, encapsulating its state, dependencies, and verification criteria.
/// </summary>
public sealed class WorkItem
{
    private int _baseVersion;
    internal State CurrentState { get; private set; }

    public WorkItemId Id { get; }
    public WorkItemId? ParentId { get; }
    public PlanId? PlanId { get; }

    public string Title => CurrentState.Title;
    public string Description => CurrentState.Description;
    public int Version => CurrentState.Version;
    public WorkItemStatus Status => CurrentState.Status;
    public WorkItemKind Kind => CurrentState.Kind;
    public WorkItemDifficulty? Difficulty => CurrentState.Difficulty;
    public WorkItemId[] Dependencies => CurrentState.Dependencies.ToArray();
    public VerificationCriterion[] VerificationCriteria => CurrentState.VerificationCriteria.ToArray();
    public DateTimeOffset CreatedAt => CurrentState.CreatedAt;
    public DateTimeOffset? UpdatedAt => CurrentState.UpdatedAt;
    public WorkExecutionId? CurrentExecutionId => CurrentState.CurrentExecutionId;
    public int AttemptCount => CurrentState.AttemptCount;

    private WorkItem(
        WorkItemId id,
        WorkItemId? parentId,
        PlanId? planId,
        State state
    )
    {
        Id = id;
        _baseVersion = state.Version;
        ParentId = parentId;
        PlanId = planId;
        CurrentState = state;
    }

    public static Result<WorkItem> New(
        WorkItemId id,
        WorkItemId? parentId,
        string title,
        string description,
        int version,
        WorkItemStatus status,
        WorkItemKind kind,
        WorkItemId[] dependencies,
        VerificationCriterion[] verificationCriteria,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt,
        WorkExecutionId? currentExecutionId,
        int attemptCount,
        PlanId? planId = null,
        WorkItemDifficulty? difficulty = null
    )
    {
        var state = new State(
            title,
            description,
            version,
            status,
            kind,
            dependencies?.ToArray()!,
            verificationCriteria?.ToArray()!,
            createdAt,
            updatedAt,
            currentExecutionId,
            attemptCount,
            difficulty
        );

        var validationResult = state.Validate();

        if (validationResult.IsFailure)
            return validationResult.Error.ToFailureResult<WorkItem>();

        var identityError = ValidateIdentities(id, parentId, planId, state);
        if (identityError is not null)
            return identityError.ToFailureResult<WorkItem>();

        return new WorkItem(id, parentId, planId, state).ToResult();
    }

    internal Result<Unit> CommitRoutingBlock(DateTimeOffset now) =>
        CommitState(CurrentState with { Status = WorkItemStatus.Blocked, UpdatedAt = now }, routingBlock: true);

    internal Result<Unit> CommitState(State next) => CommitState(next, routingBlock: false);

    private Result<Unit> CommitState(State next, bool routingBlock)
    {
        var result = PrepareState(next, routingBlock);
        if (!result.IsSuccessGetValue(out var prepared))
            return result.Error.ToFailureResult<Unit>();

        ApplyPreparedState(prepared);
        return Result<Unit>.Success();
    }

    internal Result<State> PrepareState(State next) => PrepareState(next, routingBlock: false);

    private Result<State> PrepareState(State next, bool routingBlock)
    {
        var identityError = ValidateIdentities(Id, ParentId, PlanId, next);
        if (identityError is not null)
            return identityError.ToFailureResult<State>();

        var validationResult = next.Validate(CurrentState, routingBlock);
        if (validationResult.IsFailure)
            return validationResult.Error.ToFailureResult<State>();

        return BumpVersion(next);
    }

    internal void ApplyPreparedState(State prepared) => CurrentState = prepared;

    private static ValidationError? ValidateIdentities(
        WorkItemId id, WorkItemId? parentId, PlanId? planId, State state)
    {
        if (id.Value == Guid.Empty || parentId?.Value == Guid.Empty || planId?.Value == Guid.Empty)
            return Error.Validation("Work item IDs must not be empty.");
        if (state.CurrentExecutionId?.Value == Guid.Empty)
            return Error.Validation("The current execution ID must not be empty.");
        if (state.Dependencies.Any(dependency => dependency.Value == Guid.Empty))
            return Error.Validation("Dependency IDs must not be empty.");
        if (state.Dependencies.Contains(id))
            return Error.Validation($"Work item {id.Value} cannot depend on itself.");
        if (state.Dependencies.Distinct().Count() != state.Dependencies.Length)
            return Error.Validation("Dependency IDs must be unique.");
        if (state.VerificationCriteria.Any(criterion => criterion is null || criterion.Id.Value == Guid.Empty))
            return Error.Validation("Verification criterion IDs must not be empty.");
        if (state.VerificationCriteria.Any(criterion =>
            !VerificationCriterion.IsValidContent(criterion.Description, criterion.VerificationMethod)))
            return Error.Validation("Verification criteria require a description and a valid verification method.");
        if (state.VerificationCriteria.Select(criterion => criterion.Id).Distinct().Count()
            != state.VerificationCriteria.Length)
            return Error.Validation("Verification criterion IDs must be unique.");
        return null;
    }

    private Result<State> BumpVersion(State next)
    {
        if (next.Version > _baseVersion)
            return next.ToResult();

        if (CurrentState.Version == int.MaxValue)
            return Error.Validation("The work item version cannot be increased further.")
                .ToFailureResult<State>();

        return (next with { Version = CurrentState.Version + 1 }).ToResult();
    }

    private static bool IsValidNextStatus(WorkItemStatus currentStatus, WorkItemStatus nextStatus)
        => currentStatus switch
        {
            WorkItemStatus.Backlog => nextStatus is WorkItemStatus.Ready or WorkItemStatus.Cancelled,
            WorkItemStatus.Ready => nextStatus is WorkItemStatus.InProgress or WorkItemStatus.Cancelled,
            WorkItemStatus.InProgress => nextStatus is WorkItemStatus.AwaitingReview
                or WorkItemStatus.Blocked
                or WorkItemStatus.Cancelled,
            WorkItemStatus.AwaitingReview => nextStatus is WorkItemStatus.Rejected
                or WorkItemStatus.Done
                or WorkItemStatus.Ready
                or WorkItemStatus.Blocked
                or WorkItemStatus.Cancelled,
            WorkItemStatus.Rejected => nextStatus is WorkItemStatus.InProgress or WorkItemStatus.Cancelled,
            WorkItemStatus.Blocked => nextStatus is WorkItemStatus.Ready or WorkItemStatus.Cancelled
                or WorkItemStatus.AwaitingReview,
            WorkItemStatus.Cancelled => false,
            WorkItemStatus.Done => false,
            _ => false
        };

    internal readonly record struct State(
        string Title,
        string Description,
        int Version,
        WorkItemStatus Status,
        WorkItemKind Kind,
        WorkItemId[] Dependencies,
        VerificationCriterion[] VerificationCriteria,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        WorkExecutionId? CurrentExecutionId,
        int AttemptCount,
        WorkItemDifficulty? Difficulty
    )
    {
        

        public class StateValidator : AbstractValidator<State>
        {
            public StateValidator()
            {
                RuleFor(x => x.Title).NotEmpty();
                RuleFor(x => x.Description).NotEmpty();
                RuleFor(x => x.Version).GreaterThanOrEqualTo(0);
                RuleFor(x => x.Status).IsInEnum();
                RuleFor(x => x.Kind).IsInEnum();
                RuleFor(x => x.Difficulty).IsInEnum();
                RuleFor(x => x.AttemptCount).GreaterThanOrEqualTo(0);
                RuleFor(x => x.CurrentExecutionId)
                    .Must((state, executionId) => state.Status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview
                        ? executionId.HasValue && state.AttemptCount > 0
                        : !executionId.HasValue || state.Status == WorkItemStatus.Blocked && state.AttemptCount > 0)
                    .WithMessage("Active executions, pending reviews, and blocked attempts require a current execution ID and a positive attempt count.");
                RuleFor(x => x.Dependencies).NotNull();
                RuleFor(x => x.VerificationCriteria).NotNull();
                RuleFor(x => x.CreatedAt).NotEmpty();
                RuleFor(x => x.UpdatedAt)
                    .GreaterThanOrEqualTo(x => x.CreatedAt)
                    .When(x => x.UpdatedAt.HasValue);
            }

            public StateValidator(State current, bool routingBlock = false) : this()
            {
                RuleFor(x => x.Version).GreaterThanOrEqualTo(current.Version);
                RuleFor(x => x.AttemptCount).GreaterThanOrEqualTo(current.AttemptCount);
                RuleFor(x => x.UpdatedAt)
                    .NotNull()
                    .When(_ => current.UpdatedAt.HasValue);
                RuleFor(x => x.UpdatedAt)
                    .GreaterThanOrEqualTo(current.UpdatedAt ?? current.CreatedAt);
                RuleFor(x => x.Status)
                    .Must(nextStatus => routingBlock
                        ? nextStatus == WorkItemStatus.Blocked
                            && current.Status is (WorkItemStatus.Ready or WorkItemStatus.Rejected)
                            && !current.CurrentExecutionId.HasValue
                        : nextStatus == current.Status || IsValidNextStatus(current.Status, nextStatus))
                    .WithMessage((_, nextStatus) => $"Cannot change status from {current.Status} to {nextStatus}.");
            }
        }

        private readonly static StateValidator Validator = new StateValidator();
        
        public static StateValidator GetValidator() => Validator;
        public static StateValidator GetValidator(State current, bool routingBlock = false) => new(current, routingBlock);

        public Result<Unit> Validate() => GetValidator().Validate(this).ToResult();
        public Result<Unit> Validate(State current, bool routingBlock = false) =>
            GetValidator(current, routingBlock).Validate(this).ToResult();
    }
}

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

public readonly record struct WorkItemId(Guid Value);