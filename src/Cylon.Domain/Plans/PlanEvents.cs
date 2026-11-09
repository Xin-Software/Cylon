using Cylon.Domain.WorkActors;

namespace Cylon.Domain.Plans;

public sealed record PlanCreated : WorkDomainEvent
{
    private readonly PlanChecklistItem[] _checklist;

    public PlanCreated(Plan plan, MutationContext context)
        : base(plan.Id.Value, nameof(Plan), context.ActorId, plan.Version, context.Now)
    {
        PlanId = plan.Id;
        Title = plan.Title;
        Body = plan.Body;
        _checklist = plan.Checklist;
        Status = plan.Status;
        Revision = plan.Revision;
        AgreedRevision = plan.AgreedRevision;
        AgreedBy = plan.AgreedBy;
        AgreedAt = plan.AgreedAt;
        CreatedAt = plan.CreatedAt;
        UpdatedAt = plan.UpdatedAt;
    }

    public PlanId PlanId { get; }
    public string Title { get; }
    public string Body { get; }
    public PlanChecklistItem[] Checklist => _checklist.ToArray();
    public PlanStatus Status { get; }
    public int Revision { get; }
    public int? AgreedRevision { get; }
    public WorkActorId? AgreedBy { get; }
    public DateTimeOffset? AgreedAt { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? UpdatedAt { get; }
}

public sealed record PlanTitleChanged : WorkDomainEvent
{
    public PlanTitleChanged(Plan plan, string oldTitle, MutationContext context)
        : base(plan.Id.Value, nameof(Plan), context.ActorId, plan.Version, context.Now)
    {
        PlanId = plan.Id;
        PreviousRevision = plan.Revision - 1;
        Revision = plan.Revision;
        OldTitle = oldTitle;
        NewTitle = plan.Title;
    }

    public PlanId PlanId { get; }
    public int PreviousRevision { get; }
    public int Revision { get; }
    public string OldTitle { get; }
    public string NewTitle { get; }
}

public sealed record PlanBodyChanged : WorkDomainEvent
{
    public PlanBodyChanged(Plan plan, string oldBody, MutationContext context)
        : base(plan.Id.Value, nameof(Plan), context.ActorId, plan.Version, context.Now)
    {
        PlanId = plan.Id;
        PreviousRevision = plan.Revision - 1;
        Revision = plan.Revision;
        OldBody = oldBody;
        NewBody = plan.Body;
    }

    public PlanId PlanId { get; }
    public int PreviousRevision { get; }
    public int Revision { get; }
    public string OldBody { get; }
    public string NewBody { get; }
}
