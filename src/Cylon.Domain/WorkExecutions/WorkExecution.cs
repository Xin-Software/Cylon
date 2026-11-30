using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using FluentValidation;
using System.Text.Json.Serialization;

namespace Cylon.Domain.WorkExecutions;

public sealed class WorkExecution : IAggregateRoot
{
    private readonly int _baseVersion;
    private State CurrentState { get; set; }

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
    public CallerAttribution? CompletionAttribution => CurrentState.Attribution;
    public int AttemptNumber { get; }
    public string? Provider { get; }
    public string? Model => CurrentState.Model;
    public string? RequestedModel { get; }
    public DateTimeOffset StartedAt { get; }
    public int Version => CurrentState.Version;
    public DateTimeOffset? CompletedAt => CurrentState.CompletedAt;
    public WorkExecutionOutcome? Outcome => CurrentState.Outcome;
    public string? Summary => CurrentState.Summary;
    public bool IsCompleted => CompletedAt.HasValue;

    private WorkExecution(WorkExecutionId id, WorkItemId workItemId, CallerAttribution startAttribution,
        WorkActorId? executorId, WorkActorKind? executorKind, int attemptNumber, string? provider,
        DateTimeOffset startedAt, State state, string? requestedModel)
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
        CurrentState = state;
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
            new State(version, completedAt, outcome, summary, completionAttribution, model), requestedModel);
        var result = Validator.Validate(execution).ToResult();
        if (result.IsSuccess)
            result = StateValidator.Validate(new StateValidation(execution, execution.CurrentState)).ToResult();
        if (result.IsFailure)
            return result.Error.ToFailureResult<WorkExecution>();

        return execution.ToResult();
    }

    internal Result<PreparedState> PrepareCompletion(
        WorkExecutionOutcome outcome, string summary, DateTimeOffset completedAt, CallerAttribution attribution,
        string? actualModel = null)
    {
        if (IsCompleted)
            return Error.Validation("A completed execution is immutable.").ToFailureResult<PreparedState>();
        if (!Enum.IsDefined(outcome) || string.IsNullOrWhiteSpace(summary))
            return Error.Validation("A valid execution outcome and summary are required.")
                .ToFailureResult<PreparedState>();
        if (completedAt == default || completedAt < StartedAt)
            return Error.Validation("Completion must not precede the execution start.")
                .ToFailureResult<PreparedState>();
        var evidence = ProposeActualModel(actualModel);
        if (!evidence.IsSuccessGetValue(out var proposed))
            return evidence.Error.ToFailureResult<PreparedState>();
        if (Version == _baseVersion && Version == int.MaxValue)
            return VersionExhausted().ToFailureResult<PreparedState>();

        return PreparedState.Prepare(this, proposed with
        {
            Version = NextVersion,
            CompletedAt = completedAt,
            Outcome = outcome,
            Summary = summary,
            Attribution = attribution
        });
    }

    internal Result<PreparedState> PrepareActualModel(string? actualModel)
    {
        var result = ProposeActualModel(actualModel);
        return result.IsSuccessGetValue(out var proposed)
            ? PreparedState.Prepare(this, proposed)
            : result.Error.ToFailureResult<PreparedState>();
    }

    private Result<State> ProposeActualModel(string? actualModel)
    {
        if (IsCompleted)
            return Error.Validation("A completed execution is immutable.").ToFailureResult<State>();
        if (actualModel is null)
            return CurrentState.ToResult();
        if (RequestedModel is null || !IsKnownModel(actualModel))
            return Error.Validation("Recording an actual model requires a routed execution and a known model.")
                .ToFailureResult<State>();
        if (Model == actualModel)
            return CurrentState.ToResult();
        if (IsKnownModel(Model))
            return Error.Validation("The actual model is already recorded.").ToFailureResult<State>();
        if (Version == _baseVersion && Version == int.MaxValue)
            return VersionExhausted().ToFailureResult<State>();
        return (CurrentState with { Model = actualModel, Version = NextVersion }).ToResult();
    }

    internal static bool IsKnownModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && !string.Equals(model.Trim(), "unknown", StringComparison.OrdinalIgnoreCase);

    private int NextVersion => Version > _baseVersion ? Version : Version + 1;

    private static ValidationError VersionExhausted() =>
        Error.Validation("The execution version cannot be increased further.");

    internal readonly record struct State(
        int Version, DateTimeOffset? CompletedAt, WorkExecutionOutcome? Outcome, string? Summary,
        CallerAttribution? Attribution, string? Model);

    internal sealed class PreparedState
    {
        private readonly WorkExecution _owner;
        private readonly State _previous;
        private readonly State _next;

        private PreparedState(WorkExecution owner, State next)
        {
            _owner = owner;
            _previous = owner.CurrentState;
            _next = next;
        }

        internal string? Model => _next.Model;

        internal static Result<PreparedState> Prepare(WorkExecution owner, State next)
        {
            var validation = new ExecutionStateValidator(owner).Validate(new StateValidation(owner, next)).ToResult();
            return validation.IsFailure
                ? validation.Error.ToFailureResult<PreparedState>()
                : new PreparedState(owner, next).ToResult();
        }

        internal void Apply()
        {
            if (_owner.CurrentState != _previous)
                throw new InvalidOperationException("The execution changed after preparation.");

            _owner.CurrentState = _next;
        }
    }

    private readonly record struct StateValidation(WorkExecution Owner, State Next);

    private sealed class ExecutionStateValidator : AbstractValidator<StateValidation>
    {
        public ExecutionStateValidator()
        {
            RuleFor(x => x.Next.Version).GreaterThanOrEqualTo(0);
            RuleFor(x => x.Next.Model).NotEmpty().When(x => x.Owner.StartAttribution?.Kind == AttributionKind.Agent);
            RuleFor(x => x.Next.Model).Null().When(x => x.Owner.StartAttribution?.Kind == AttributionKind.Human);
            RuleFor(x => x.Next.CompletedAt)
                .Must((input, end) => end.HasValue
                    ? end.Value != default && end.Value >= input.Owner.StartedAt
                        && input.Next.Outcome.HasValue && Enum.IsDefined(input.Next.Outcome.Value)
                        && !string.IsNullOrWhiteSpace(input.Next.Summary) && input.Next.Attribution is not null
                    : input.Next.Outcome is null && input.Next.Summary is null && input.Next.Attribution is null)
                .WithMessage("Completion requires a valid time, outcome, and summary together.");
        }

        public ExecutionStateValidator(WorkExecution current) : this()
        {
            RuleFor(x => x.Next).Must(next => !current.IsCompleted
                && next.Version == (next == current.CurrentState ? current.Version : current.NextVersion)
                && (next == current.CurrentState || current.Version > current._baseVersion || current.Version < int.MaxValue))
                .WithMessage("An execution change must advance its version and preserve completed data.");
            RuleFor(x => x.Next.Model).Must(model => current.Model == model
                || (current.RequestedModel is not null && !IsKnownModel(current.Model) && IsKnownModel(model)))
                .WithMessage("An execution can only record a known model once.");
        }
    }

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
            RuleFor(x => x.StartedAt).NotEmpty();
            RuleFor(x => x.Provider).NotEmpty().When(x => x.StartAttribution?.Kind == AttributionKind.Agent);
            RuleFor(x => x.RequestedModel)
                .Must((execution, requested) => requested is null
                    || execution.StartAttribution?.Kind == AttributionKind.Agent && !string.IsNullOrWhiteSpace(requested))
                .WithMessage("A requested model must be nonblank and belong to an agent execution.");
            RuleFor(x => x.Provider).Null().When(x => x.StartAttribution?.Kind == AttributionKind.Human);

        }
    }

    private static AttributionKind LegacyKind(WorkActorKind kind) => kind switch
    {
        WorkActorKind.Human => AttributionKind.Human,
        WorkActorKind.Agent => AttributionKind.Agent,
        _ => AttributionKind.Unknown
    };

    private static readonly ExecutionValidator Validator = new();
    private static readonly ExecutionStateValidator StateValidator = new();
}

public enum WorkExecutionOutcome
{
    Succeeded = 10,
    Failed = 20,
    Abandoned = 30
}

public readonly record struct WorkExecutionId(Guid Value);
