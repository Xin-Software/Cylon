namespace Cylon.Domain.WorkActors;

public static class WorkActorMutations
{
    public static Result<(WorkActor, Event[])> CreateHuman(
        string displayName, MutationContext context, WorkActorId? id = null) =>
        Create(WorkActorKind.Human, displayName, null, context, id);

    public static Result<(WorkActor, Event[])> CreateAgent(
        string displayName, AgentProfileId profileId, MutationContext context, WorkActorId? id = null) =>
        Create(WorkActorKind.Agent, displayName, profileId, context, id);

    public static Result<(WorkActor, Event[])> Deactivate(
        this WorkActor workActor, MutationContext context)
    {
        var contextError = ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkActor, Event[])>();

        if (!workActor.IsActive)
            return (workActor, Array.Empty<Event>()).ToResult();

        var commitResult = workActor.CommitState(workActor.CurrentState with { IsActive = false });
        if (commitResult.IsFailure)
            return commitResult.Error.ToFailureResult<(WorkActor, Event[])>();

        Event[] events = [ new WorkActorDeactivated(workActor, context) ];
        return (workActor, events).ToResult();
    }

    internal static ValidationError? ValidateContext(MutationContext? context)
    {
        if (context is null)
            return Error.Validation("A mutation context is required.");
        if (context.ActorId.Value == Guid.Empty)
            return Error.Validation("The mutation actor ID must not be empty.");
        if (context.Now == default)
            return Error.Validation("The mutation time must not be default.");
        return null;
    }

    private static Result<(WorkActor, Event[])> Create(
        WorkActorKind kind,
        string displayName,
        AgentProfileId? profileId,
        MutationContext context,
        WorkActorId? id)
    {
        var contextError = ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkActor, Event[])>();

        var createResult = WorkActor.New(
            id ?? new WorkActorId(GuidFactory.New()), kind, displayName, profileId, 1, true);
        if (!createResult.IsSuccessGetValue(out var workActor))
            return createResult.Error.ToFailureResult<(WorkActor, Event[])>();

        Event[] events = [ new WorkActorCreated(workActor, context) ];
        return (workActor, events).ToResult();
    }
}
