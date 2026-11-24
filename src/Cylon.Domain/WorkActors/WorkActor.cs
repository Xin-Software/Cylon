using FluentValidation;

namespace Cylon.Domain.WorkActors;

public sealed class WorkActor : IAggregateRoot
{
    private readonly int _baseVersion;

    internal State CurrentState { get; private set; }

    public WorkActorId Id { get; }
    public WorkActorKind Kind => CurrentState.Kind;
    public string DisplayName => CurrentState.DisplayName;
    public AgentProfileId? ProfileId => CurrentState.ProfileId;
    public bool IsActive => CurrentState.IsActive;
    public int Version => CurrentState.Version;

    private WorkActor(WorkActorId id, State state)
    {
        Id = id;
        _baseVersion = state.Version;
        CurrentState = state;
    }

    public static Result<WorkActor> New(
        WorkActorId id,
        WorkActorKind kind,
        string displayName,
        AgentProfileId? profileId,
        int version,
        bool isActive)
    {
        if (id.Value == Guid.Empty)
            return Error.Validation("A work actor ID must not be empty.").ToFailureResult<WorkActor>();

        var state = new State(kind, displayName, profileId, isActive, version);
        var validationResult = state.Validate();

        if (validationResult.IsFailure)
            return validationResult.Error.ToFailureResult<WorkActor>();

        return new WorkActor(id, state).ToResult();
    }

    internal Result<Unit> CommitState(State next)
    {
        var validationResult = next.Validate(CurrentState);
        if (validationResult.IsFailure)
            return validationResult.Error.ToFailureResult<Unit>();

        if (next.Version <= _baseVersion)
        {
            if (CurrentState.Version == int.MaxValue)
                return Error.Validation("The work actor version cannot be increased further.")
                    .ToFailureResult<Unit>();

            next = next with { Version = CurrentState.Version + 1 };
        }

        CurrentState = next;
        return Result<Unit>.Success();
    }

    internal readonly record struct State(
        WorkActorKind Kind,
        string DisplayName,
        AgentProfileId? ProfileId,
        bool IsActive,
        int Version)
    {
        public sealed class StateValidator : AbstractValidator<State>
        {
            public StateValidator()
            {
                RuleFor(state => state.Kind).IsInEnum();
                RuleFor(state => state.DisplayName).NotEmpty();
                RuleFor(state => state.ProfileId)
                    .Must((state, profileId) => state.Kind switch
                    {
                        WorkActorKind.Human => !profileId.HasValue,
                        WorkActorKind.Agent => profileId.HasValue && profileId.Value.Value != Guid.Empty,
                        _ => false
                    })
                    .WithMessage("A profile ID is required for agents and is not allowed for humans.");
                RuleFor(state => state.Version).GreaterThanOrEqualTo(0);
            }

            public StateValidator(State current) : this()
            {
                RuleFor(state => state.Version).GreaterThanOrEqualTo(current.Version);
                RuleFor(state => state.Kind).Equal(current.Kind);
                RuleFor(state => state.ProfileId).Equal(current.ProfileId);
                RuleFor(state => state.IsActive)
                    .Must(isActive => !isActive || current.IsActive)
                    .WithMessage("A deactivated work actor cannot be activated.");
            }
        }

        private static readonly StateValidator Validator = new();

        public Result<Unit> Validate() => Validator.Validate(this).ToResult();
        public Result<Unit> Validate(State current) => new StateValidator(current).Validate(this).ToResult();
    }
}

public enum WorkActorKind
{
    Human = 10,
    Agent = 20
}

public readonly record struct WorkActorId(Guid Value);