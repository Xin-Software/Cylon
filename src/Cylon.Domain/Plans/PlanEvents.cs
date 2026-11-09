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
