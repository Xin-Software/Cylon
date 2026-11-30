namespace Cylon.Domain.WorkActors;

public static class AgentProfileMutations
{
    public static Result<(AgentProfile, Event[])> Create(
        string name,
        string provider,
        string model,
        MutationContext context)
    {
        var contextError = WorkActorMutations.ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(AgentProfile, Event[])>();

        var createResult = AgentProfile.New(
            new AgentProfileId(GuidFactory.New()), name, provider, model);
        if (!createResult.IsSuccessGetValue(out var profile))
            return createResult.Error.ToFailureResult<(AgentProfile, Event[])>();

        Event[] events = [ new AgentProfileCreated(profile, context) ];
        return (profile, events).ToResult();
    }
}
