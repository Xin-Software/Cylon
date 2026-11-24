using Cylon.Domain.WorkActors;
using FluentValidation;

namespace Cylon.Domain.Plans;

public readonly record struct PlanId(Guid Value);

public readonly record struct PlanChecklistItemId(Guid Value);

public enum PlanStatus
{
    Draft = 10,
    Agreed = 20,
    Closed = 80,
    Abandoned = 99
}

public sealed class Plan : IAggregateRoot
{
    private readonly int _baseVersion;
    internal State CurrentState { get; private set; }

    public PlanId Id { get; }
    public string Title => CurrentState.Title;
    public string Body => CurrentState.Body;
    public PlanChecklistItem[] Checklist => CurrentState.Checklist.ToArray();
    public PlanStatus Status => CurrentState.Status;
    public int Version => CurrentState.Version;
    public int Revision => CurrentState.Revision;
    public int? AgreedRevision => CurrentState.AgreedRevision;
    public WorkActorId? AgreedBy => CurrentState.AgreedBy;
    public DateTimeOffset? AgreedAt => CurrentState.AgreedAt;
    public CallerAttribution? AgreementAttribution => CurrentState.AgreementAttribution;
    public DateTimeOffset CreatedAt => CurrentState.CreatedAt;
    public DateTimeOffset? UpdatedAt => CurrentState.UpdatedAt;

    private Plan(PlanId id, State state)
    {
        Id = id;
        _baseVersion = state.Version;
        CurrentState = state;
    }

    public static Result<Plan> New(
        PlanId id,
        string title,
        string body,
        PlanChecklistItem[] checklist,
        PlanStatus status,
        int version,
        int revision,
        int? agreedRevision,
        WorkActorId? agreedBy,
        DateTimeOffset? agreedAt,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt,
        CallerAttribution? agreementAttribution = null)
    {
        if (id.Value == Guid.Empty)
            return Error.Validation("A plan ID must not be empty.").ToFailureResult<Plan>();
        if (checklist is null)
            return Error.Validation("The plan checklist is required.").ToFailureResult<Plan>();

        var state = new State(
            title,
            body,
            Array.AsReadOnly(checklist.ToArray()),
            status,
            version,
            revision,
            agreedRevision,
            agreedBy,
            agreedAt,
            agreementAttribution,
            createdAt,
            updatedAt);
        var validation = state.Validate();
        return validation.IsFailure
            ? validation.Error.ToFailureResult<Plan>()
            : new Plan(id, state).ToResult();
    }

    internal Result<Unit> CommitState(State next)
    {
        if (next.Checklist is not null && !ReferenceEquals(next.Checklist, CurrentState.Checklist))
            next = next with { Checklist = Array.AsReadOnly(next.Checklist.ToArray()) };

        var validation = next.Validate(CurrentState);
        if (validation.IsFailure)
            return validation.Error.ToFailureResult<Unit>();

        if (next.Version <= _baseVersion)
        {
            if (CurrentState.Version == int.MaxValue)
                return Error.Validation("The plan version cannot be increased further.")
                    .ToFailureResult<Unit>();
            next = next with { Version = CurrentState.Version + 1 };
        }

        CurrentState = next;
        return Result<Unit>.Success();
    }

    internal readonly record struct State(
        string Title,
        string Body,
        IReadOnlyList<PlanChecklistItem> Checklist,
        PlanStatus Status,
        int Version,
        int Revision,
        int? AgreedRevision,
        WorkActorId? AgreedBy,
        DateTimeOffset? AgreedAt,
        CallerAttribution? AgreementAttribution,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt)
    {
        private static readonly StateValidator Validator = new();

        public Result<Unit> Validate() => Validator.Validate(this).ToResult();

        public Result<Unit> Validate(State current) => new StateValidator(current).Validate(this).ToResult();

        private sealed class StateValidator : AbstractValidator<State>
        {
            public StateValidator()
            {
                ClassLevelCascadeMode = CascadeMode.Stop;
                RuleFor(state => state).Custom((state, context) =>
                {
                    if (state.GetStateError() is { } error)
                        context.AddFailure(error.Message);
                });
            }

            public StateValidator(State current) : this()
            {
                RuleFor(state => state).Custom((state, context) =>
                {
                    if (state.GetTransitionError(current) is { } error)
                        context.AddFailure(error.Message);
                });
            }
        }

        private ValidationError? GetStateError()
        {
            if (string.IsNullOrWhiteSpace(Title))
                return Error.Validation("A plan title must not be blank.");
            if (Body is null)
                return Error.Validation("A plan body is required.");
            if (Checklist is null || Checklist.Any(item => item is null)
                || Checklist.Select(item => item.Id).Distinct().Count() != Checklist.Count)
                return Error.Validation("Plan checklist entries must have unique IDs and nonblank text.");
            if (!Enum.IsDefined(Status) || Version < 0 || Revision < 1)
                return Error.Validation("A plan status, version, and revision must be valid.");
            if (CreatedAt == default || (UpdatedAt.HasValue
                && (UpdatedAt.Value == default || UpdatedAt.Value < CreatedAt)))
                return Error.Validation("Plan timestamps must be valid and in order.");
            if (AgreedBy?.Value == Guid.Empty || (AgreedAt.HasValue && AgreedAt.Value == default))
                return Error.Validation("Plan agreement identity and time must be valid.");
            if (AgreementAttribution is { } attribution
                && (attribution.Source != AttributionSource.Caller
                    || attribution.Kind is not (AttributionKind.Human or AttributionKind.Agent)
                    || attribution.Label is not null && string.IsNullOrWhiteSpace(attribution.Label)))
                return Error.Validation("Plan agreement attribution must be a valid caller claim.");

            var hasAgreement = AgreedRevision.HasValue || AgreedBy.HasValue
                || AgreedAt.HasValue || AgreementAttribution is not null;
            if (hasAgreement != (AgreedRevision.HasValue && AgreedAt.HasValue)
                || (hasAgreement && (AgreedRevision < 1 || AgreedRevision > Revision
                    || AgreedAt < CreatedAt || !UpdatedAt.HasValue || AgreedAt > UpdatedAt))
                || (Status == PlanStatus.Agreed && !hasAgreement)
                || (Status == PlanStatus.Draft && hasAgreement))
                return Error.Validation("Plan agreement fields must match the plan status and revision.");

            return null;
        }

        private ValidationError? GetTransitionError(State current)
        {
            if (Version < current.Version || Revision < current.Revision
                || UpdatedAt < current.UpdatedAt)
                return Error.Validation("Plan versions, revisions, and timestamps cannot move backwards.");
            if (current.Status is PlanStatus.Closed or PlanStatus.Abandoned
                || !IsValidNextStatus(current.Status, Status))
                return Error.Validation($"Cannot change plan status from {current.Status} to {Status}.");

            var contentChanged = !string.Equals(Title, current.Title, StringComparison.Ordinal)
                || !string.Equals(Body, current.Body, StringComparison.Ordinal)
                || !HasSameChecklistContent(Checklist, current.Checklist);
            if ((contentChanged && Revision != current.Revision + 1)
                || (!contentChanged && Revision != current.Revision)
                || (this != current && !UpdatedAt.HasValue))
                return Error.Validation("Plan content revisions and update timestamps must match state changes.");
            return null;
        }

        private static bool HasSameChecklistContent(
            IReadOnlyList<PlanChecklistItem> checklist, IReadOnlyList<PlanChecklistItem> currentChecklist)
        {
            if (checklist.Count != currentChecklist.Count)
                return false;
            for (var index = 0; index < checklist.Count; index++)
            {
                if (checklist[index].Id != currentChecklist[index].Id
                    || !string.Equals(checklist[index].Text, currentChecklist[index].Text, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private static bool IsValidNextStatus(PlanStatus current, PlanStatus next) =>
            current switch
            {
                PlanStatus.Draft => next is PlanStatus.Draft or PlanStatus.Agreed
                    or PlanStatus.Closed or PlanStatus.Abandoned,
                PlanStatus.Agreed => next is PlanStatus.Agreed or PlanStatus.Draft
                    or PlanStatus.Closed or PlanStatus.Abandoned,
                _ => false
            };
    }
}
