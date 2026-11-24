using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using FluentValidation;
using System.Text.Json.Serialization;

namespace Cylon.Domain.WorkExecutions;

public sealed class WorkExecution
{
    private readonly int _baseVersion;
    private ExecutionState _state;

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
    public CallerAttribution? CompletionAttribution => _state.Attribution;
    public int AttemptNumber { get; }
    public string? Provider { get; }
    public string? Model => _state.Model;
    public string? RequestedModel { get; }
    public DateTimeOffset StartedAt { get; }
    public int Version => _state.Version;
    public DateTimeOffset? CompletedAt => _state.CompletedAt;
    public WorkExecutionOutcome? Outcome => _state.Outcome;
    public string? Summary => _state.Summary;
    public bool IsCompleted => CompletedAt.HasValue;

    private WorkExecution(WorkExecutionId id, WorkItemId workItemId, CallerAttribution startAttribution,
        WorkActorId? executorId, WorkActorKind? executorKind, int attemptNumber, string? provider,
        DateTimeOffset startedAt, ExecutionState state, string? requestedModel)
    {
        Id = id;
        WorkItemId = workItemId;
        LegacyExecutorId = executorId;
        LegacyExecutorKind = executorKind;
        StartAttribution = startAttribution;
        AttemptNumber = attemptNumber;
        Provider = provider;
        RequestedModel = requestedModel;
        StartedAt = startedAt;
        _baseVersion = state.Version;
        _state = state;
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
        WorkActorId? legacyExecutorId = null, WorkActorKind? legacyExecutorKind = null, string? requestedModel = null)
    {
        var execution = new WorkExecution(id, workItemId, startAttribution, legacyExecutorId,
            legacyExecutorKind, attemptNumber, provider, startedAt,
            new ExecutionState(version, completedAt, outcome, summary, completionAttribution, model), requestedModel);
        var result = Validator.Validate(execution).ToResult();
        if (result.IsFailure)
            return result.Error.ToFailureResult<WorkExecution>();

        return execution.ToResult();
    }

    internal Result<ExecutionState> PrepareCompletion(
        WorkExecutionOutcome outcome, string summary, DateTimeOffset completedAt, CallerAttribution attribution,
        string? actualModel = null)
    {
        if (IsCompleted)
            return Error.Validation("A completed execution is immutable.").ToFailureResult<ExecutionState>();
        if (!Enum.IsDefined(outcome) || string.IsNullOrWhiteSpace(summary))
            return Error.Validation("A valid execution outcome and summary are required.")
                .ToFailureResult<ExecutionState>();
        if (completedAt == default || completedAt < StartedAt)
            return Error.Validation("Completion must not precede the execution start.")
                .ToFailureResult<ExecutionState>();
        var evidence = PrepareActualModel(actualModel);
        if (!evidence.IsSuccessGetValue(out var prepared))
            return evidence.Error.ToFailureResult<ExecutionState>();
        if (Version == _baseVersion && Version == int.MaxValue)
            return ExecutionVersionExhausted();

        return (prepared with
        {
            Version = NextVersion,
            CompletedAt = completedAt,
            Outcome = outcome,
            Summary = summary,
            Attribution = attribution
        }).ToResult();
    }

    internal Result<ExecutionState> PrepareActualModel(string? actualModel)
    {
        if (IsCompleted)
            return Error.Validation("A completed execution is immutable.").ToFailureResult<ExecutionState>();
        if (actualModel is null)
            return _state.ToResult();
        if (RequestedModel is null || !IsKnownModel(actualModel))
            return Error.Validation("Recording an actual model requires a routed execution and a known model.")
                .ToFailureResult<ExecutionState>();
        if (Model == actualModel)
            return _state.ToResult();
        if (IsKnownModel(Model))
            return Error.Validation("The actual model is already recorded.").ToFailureResult<ExecutionState>();
        if (Version == _baseVersion && Version == int.MaxValue)
            return ExecutionVersionExhausted();
        return (_state with { Model = actualModel, Version = NextVersion }).ToResult();
    }

    internal static bool IsKnownModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && !string.Equals(model.Trim(), "unknown", StringComparison.OrdinalIgnoreCase);

    internal void ApplyPreparedState(ExecutionState prepared) => _state = prepared;

    private int NextVersion => Version > _baseVersion ? Version : Version + 1;

    private static Result<ExecutionState> ExecutionVersionExhausted() =>
        Error.Validation("The execution version cannot be increased further.").ToFailureResult<ExecutionState>();

    internal readonly record struct ExecutionState(
        int Version, DateTimeOffset? CompletedAt, WorkExecutionOutcome? Outcome, string? Summary,
        CallerAttribution? Attribution, string? Model);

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
            RuleFor(x => x.RequestedModel)
                .Must((execution, requested) => requested is null
                    || execution.StartAttribution?.Kind == AttributionKind.Agent && !string.IsNullOrWhiteSpace(requested))
                .WithMessage("A requested model must be nonblank and belong to an agent execution.");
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
