using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using FluentValidation;
using System.Text.Json.Serialization;

namespace Cylon.Domain.WorkExecutions;

public sealed class WorkExecution
{
    private readonly int _baseVersion;
    private CompletionState _completion;

    public WorkExecutionId Id { get; }
    public WorkItemId WorkItemId { get; }
    [JsonPropertyName(nameof(ExecutorId))]
    public WorkActorId? LegacyExecutorId { get; }
    [JsonPropertyName(nameof(ExecutorKind))]
    public WorkActorKind? LegacyExecutorKind { get; }
    // These adapters keep legacy persistence and review consumers explicit during migration.
    [JsonIgnore]
    public WorkActorId ExecutorId => LegacyExecutorId
        ?? throw new InvalidOperationException("A caller-attributed execution has no legacy executor ID.");
    [JsonIgnore]
    public WorkActorKind ExecutorKind => LegacyExecutorKind
        ?? throw new InvalidOperationException("A caller-attributed execution has no legacy executor kind.");
    public CallerAttribution StartAttribution { get; }
    public CallerAttribution? CompletionAttribution => _completion.Attribution;
    public int AttemptNumber { get; }
    public string? Provider { get; }
    public string? Model { get; }
    public DateTimeOffset StartedAt { get; }
    public int Version => _completion.Version;
    public DateTimeOffset? CompletedAt => _completion.CompletedAt;
    public WorkExecutionOutcome? Outcome => _completion.Outcome;
    public string? Summary => _completion.Summary;
    public bool IsCompleted => CompletedAt.HasValue;

    private WorkExecution(WorkExecutionId id, WorkItemId workItemId, CallerAttribution startAttribution,
        WorkActorId? executorId, WorkActorKind? executorKind, int attemptNumber, string? provider,
        string? model, DateTimeOffset startedAt, CompletionState completion)
    {
        Id = id;
        WorkItemId = workItemId;
        LegacyExecutorId = executorId;
        LegacyExecutorKind = executorKind;
        StartAttribution = startAttribution;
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
        return New(id, workItemId, CallerAttribution.CreateLegacy(LegacyKind(executorKind), null).ToValueOrThrow(),
            attemptNumber, provider, model, version, startedAt, completedAt, outcome, summary,
            completedAt.HasValue ? CallerAttribution.UnknownLegacy() : null, executorId, executorKind);
    }

    public static Result<WorkExecution> New(WorkExecutionId id, WorkItemId workItemId,
        CallerAttribution startAttribution, int attemptNumber, string? provider, string? model,
        int version, DateTimeOffset startedAt, DateTimeOffset? completedAt,
        WorkExecutionOutcome? outcome, string? summary, CallerAttribution? completionAttribution,
        WorkActorId? legacyExecutorId = null, WorkActorKind? legacyExecutorKind = null)
    {
        var execution = new WorkExecution(id, workItemId, startAttribution, legacyExecutorId,
            legacyExecutorKind, attemptNumber, provider, model, startedAt,
            new CompletionState(version, completedAt, outcome, summary, completionAttribution));
        var result = Validator.Validate(execution).ToResult();
        if (result.IsFailure)
            return result.Error.ToFailureResult<WorkExecution>();

        return execution.ToResult();
    }

    internal Result<CompletionState> PrepareCompletion(
        WorkExecutionOutcome outcome, string summary, DateTimeOffset completedAt, CallerAttribution attribution)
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
            completedAt, outcome, summary, attribution).ToResult();
    }

    internal void ApplyPreparedCompletion(CompletionState prepared) => _completion = prepared;

    internal readonly record struct CompletionState(
        int Version, DateTimeOffset? CompletedAt, WorkExecutionOutcome? Outcome, string? Summary,
        CallerAttribution? Attribution);

    private sealed class ExecutionValidator : AbstractValidator<WorkExecution>
    {
        public ExecutionValidator()
        {
            RuleFor(x => x.Id.Value).NotEmpty();
            RuleFor(x => x.WorkItemId.Value).NotEmpty();
            RuleFor(x => x.StartAttribution).NotNull()
                .Must((execution, attribution) => execution.LegacyExecutorKind is null
                    || attribution is { Source: AttributionSource.Legacy }
                        && attribution.Kind == LegacyKind(execution.LegacyExecutorKind.Value))
                .WithMessage("Start attribution must preserve the stored legacy executor kind.");
            RuleFor(x => x.LegacyExecutorId)
                .Must(id => id is null || id.Value.Value != Guid.Empty);
            RuleFor(x => x.LegacyExecutorKind)
                .Must(kind => kind is null || Enum.IsDefined(kind.Value));
            RuleFor(x => x.LegacyExecutorId.HasValue)
                .Equal(x => x.LegacyExecutorKind.HasValue);
            RuleFor(x => x.AttemptNumber).GreaterThan(0);
            RuleFor(x => x.Version).GreaterThanOrEqualTo(0);
            RuleFor(x => x.StartedAt).NotEmpty();
            RuleFor(x => x.Provider).NotEmpty().When(x => x.StartAttribution?.Kind == AttributionKind.Agent);
            RuleFor(x => x.Model).NotEmpty().When(x => x.StartAttribution?.Kind == AttributionKind.Agent);
            RuleFor(x => x.Provider).Null().When(x => x.StartAttribution?.Kind == AttributionKind.Human);
            RuleFor(x => x.Model).Null().When(x => x.StartAttribution?.Kind == AttributionKind.Human);
            RuleFor(x => x.CompletedAt)
                .Must((execution, end) => end.HasValue
                    ? end.Value != default && end.Value >= execution.StartedAt
                        && execution.Outcome.HasValue && Enum.IsDefined(execution.Outcome.Value)
                        && !string.IsNullOrWhiteSpace(execution.Summary) && execution.CompletionAttribution is not null
                    : execution.Outcome is null && execution.Summary is null && execution.CompletionAttribution is null)
                .WithMessage("Completion requires a valid time, outcome, and summary together.");
        }
    }

    private static AttributionKind LegacyKind(WorkActorKind kind) => kind switch
    {
        WorkActorKind.Human => AttributionKind.Human,
        WorkActorKind.Agent => AttributionKind.Agent,
        _ => AttributionKind.Unknown
    };

    private static readonly ExecutionValidator Validator = new();
}

public enum WorkExecutionOutcome
{
    Succeeded = 10,
    Failed = 20,
    Abandoned = 30
}

public readonly record struct WorkExecutionId(Guid Value);
