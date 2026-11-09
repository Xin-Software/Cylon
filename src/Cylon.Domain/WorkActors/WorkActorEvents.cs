namespace Cylon.Domain.WorkActors;

public sealed record WorkActorCreated : WorkDomainEvent
{
    public WorkActorCreated(WorkActor workActor, MutationContext context)
        : base(workActor.Id.Value, nameof(WorkActor), context.ActorId, workActor.Version, context.Now)
    {
        Kind = workActor.Kind;
        DisplayName = workActor.DisplayName;
        ProfileId = workActor.ProfileId;
        IsActive = workActor.IsActive;
    }

    public WorkActorKind Kind { get; }
    public string DisplayName { get; }
    public AgentProfileId? ProfileId { get; }
    public bool IsActive { get; }
}

public sealed record WorkActorDeactivated : WorkDomainEvent
{
    public WorkActorDeactivated(WorkActor workActor, MutationContext context)
        : base(workActor.Id.Value, nameof(WorkActor), context.ActorId, workActor.Version, context.Now)
    {
        Kind = workActor.Kind;
        DisplayName = workActor.DisplayName;
        ProfileId = workActor.ProfileId;
    }

    public WorkActorKind Kind { get; }
    public string DisplayName { get; }
    public AgentProfileId? ProfileId { get; }
}
