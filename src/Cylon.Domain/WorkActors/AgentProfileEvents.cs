namespace Cylon.Domain.WorkActors;

public sealed record AgentProfileCreated : WorkDomainEvent
{
    public AgentProfileCreated(AgentProfile profile, MutationContext context)
        : base(profile.Id.Value, nameof(AgentProfile), context.ActorId, 1, context.Now)
    {
        Name = profile.Name;
        Provider = profile.Provider;
        Model = profile.Model;
    }

    public string Name { get; }
    public string Provider { get; }
    public string Model { get; }
}
