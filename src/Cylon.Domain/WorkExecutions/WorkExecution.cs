using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using FluentValidation;

namespace Cylon.Domain.WorkExecutions;

public sealed class WorkExecution
{
    private readonly int _baseVersion;
    private CompletionState _completion;

    public WorkExecutionId Id { get; }
    public WorkItemId WorkItemId { get; }
    public WorkActorId ExecutorId { get; }
    public WorkActorKind ExecutorKind { get; }
    public int AttemptNumber { get; }
    public string? Provider { get; }
    public string? Model { get; }
    public DateTimeOffset StartedAt { get; }
    public int Version => _completion.Version;
    public DateTimeOffset? CompletedAt => _completion.CompletedAt;
    public WorkExecutionOutcome? Outcome => _completion.Outcome;
    public string? Summary => _completion.Summary;
    public bool IsCompleted => CompletedAt.HasValue;

    private WorkExecution(WorkExecutionId id, WorkItemId workItemId, WorkActorId executorId,
        WorkActorKind executorKind, int attemptNumber, string? provider, string? model,
        DateTimeOffset startedAt, CompletionState completion)
    {
        Id = id;
        WorkItemId = workItemId;
        ExecutorId = executorId;
        ExecutorKind = executorKind;
        AttemptNumber = attemptNumber;
        Provider = provider;
        Model = model;
        StartedAt = startedAt;
        _baseVersion = completion.Version;
        _completion = completion;
    }

    public static Result<WorkExecution> New(WorkExecutionId id, WorkItemId workItemId,
        WorkActorId executorId, WorkActorKind executorKind, int attemptNumber,
        string? provider, string? model, int version, DateTimeOffset startedAt,
        DateTimeOffset? completedAt, WorkExecutionOutcome? outcome, string? summary)
    {
        var execution = new WorkExecution(id, workItemId, executorId, executorKind, attemptNumber,
            provider, model, startedAt, new CompletionState(version, completedAt, outcome, summary));
        var result = Validator.Validate(execution).ToResult();
        if (result.IsFailure)
            return result.Error.ToFailureResult<WorkExecution>();

        return execution.ToResult();
    }

    internal Result<CompletionState> PrepareCompletion(
        WorkExecutionOutcome outcome, string summary, DateTimeOffset completedAt)
    {
        if (IsCompleted)
            return Error.Validation("A completed execution is immutable.").ToFailureResult<CompletionState>();
        if (!Enum.IsDefined(outcome) || string.IsNullOrWhiteSpace(summary))
            return Error.Validation("A valid execution outcome and summary are required.")
                .ToFailureResult<CompletionState>();
        if (completedAt == default || completedAt < StartedAt)
            return Error.Validation("Completion must not precede the execution start.")
                .ToFailureResult<CompletionState>();
        if (Version <= _baseVersion && Version == int.MaxValue)
            return Error.Validation("The execution version cannot be increased further.")
                .ToFailureResult<CompletionState>();

        return new CompletionState(Version > _baseVersion ? Version : Version + 1,
            completedAt, outcome, summary).ToResult();
    }

    internal void ApplyPreparedCompletion(CompletionState prepared) => _completion = prepared;

    internal readonly record struct CompletionState(
        int Version, DateTimeOffset? CompletedAt, WorkExecutionOutcome? Outcome, string? Summary);

    private sealed class ExecutionValidator : AbstractValidator<WorkExecution>
    {
        public ExecutionValidator()
        {
            RuleFor(x => x.Id.Value).NotEmpty();
            RuleFor(x => x.WorkItemId.Value).NotEmpty();
            RuleFor(x => x.ExecutorId.Value).NotEmpty();
            RuleFor(x => x.ExecutorKind).IsInEnum();
            RuleFor(x => x.AttemptNumber).GreaterThan(0);
            RuleFor(x => x.Version).GreaterThanOrEqualTo(0);
            RuleFor(x => x.StartedAt).NotEmpty();
            RuleFor(x => x.Provider).NotEmpty().When(x => x.ExecutorKind == WorkActorKind.Agent);
            RuleFor(x => x.Model).NotEmpty().When(x => x.ExecutorKind == WorkActorKind.Agent);
            RuleFor(x => x.Provider).Null().When(x => x.ExecutorKind == WorkActorKind.Human);
            RuleFor(x => x.Model).Null().When(x => x.ExecutorKind == WorkActorKind.Human);
            RuleFor(x => x.CompletedAt)
                .Must((execution, end) => end.HasValue
                    ? end.Value != default && end.Value >= execution.StartedAt
                        && execution.Outcome.HasValue && Enum.IsDefined(execution.Outcome.Value)
                        && !string.IsNullOrWhiteSpace(execution.Summary)
                    : execution.Outcome is null && execution.Summary is null)
                .WithMessage("Completion requires a valid time, outcome, and summary together.");
        }
    }

    private static readonly ExecutionValidator Validator = new();
}

public enum WorkExecutionOutcome
{
    Succeeded = 10,
    Failed = 20,
    Abandoned = 30
}

public readonly record struct WorkExecutionId(Guid Value);
