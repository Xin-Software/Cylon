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

public abstract record PlanChecklistChanged : WorkDomainEvent
{
    private readonly PlanChecklistItem[] _oldChecklist;
    private readonly PlanChecklistItem[] _newChecklist;

    protected PlanChecklistChanged(
        Plan plan, PlanChecklistItem[] oldChecklist, PlanChecklistItem[] newChecklist, MutationContext context)
        : base(plan.Id.Value, nameof(Plan), context.ActorId, plan.Version, context.Now)
    {
        PlanId = plan.Id;
        PreviousRevision = plan.Revision - 1;
        Revision = plan.Revision;
        _oldChecklist = oldChecklist.ToArray();
        _newChecklist = newChecklist.ToArray();
    }

    public PlanId PlanId { get; }
    public int PreviousRevision { get; }
    public int Revision { get; }
    public PlanChecklistItem[] OldChecklist => _oldChecklist.ToArray();
    public PlanChecklistItem[] NewChecklist => _newChecklist.ToArray();
}

public sealed record PlanChecklistItemAdded : PlanChecklistChanged
{
    public PlanChecklistItemAdded(
        Plan plan, PlanChecklistItem[] oldChecklist, PlanChecklistItem addedItem, MutationContext context)
        : base(plan, oldChecklist, plan.Checklist, context) =>
        AddedItem = addedItem;

    public PlanChecklistItem AddedItem { get; }
}

public sealed record PlanChecklistItemEdited : PlanChecklistChanged
{
    public PlanChecklistItemEdited(
        Plan plan,
        PlanChecklistItem[] oldChecklist,
        PlanChecklistItem oldItem,
        PlanChecklistItem newItem,
        MutationContext context)
        : base(plan, oldChecklist, plan.Checklist, context)
    {
        OldItem = oldItem;
        NewItem = newItem;
    }

    public PlanChecklistItem OldItem { get; }
    public PlanChecklistItem NewItem { get; }
}

public sealed record PlanChecklistItemRemoved : PlanChecklistChanged
{
    public PlanChecklistItemRemoved(
        Plan plan, PlanChecklistItem[] oldChecklist, PlanChecklistItem removedItem, MutationContext context)
        : base(plan, oldChecklist, plan.Checklist, context) =>
        RemovedItem = removedItem;

    public PlanChecklistItem RemovedItem { get; }
}

public sealed record PlanChecklistReordered : PlanChecklistChanged
{
    public PlanChecklistReordered(
        Plan plan,
        PlanChecklistItem[] oldChecklist,
        PlanChecklistItem[] newChecklist,
        MutationContext context)
        : base(plan, oldChecklist, newChecklist, context) { }
}

public sealed record PlanChecklistItemCheckChanged : PlanChecklistChanged
{
    public PlanChecklistItemCheckChanged(
        Plan plan,
        PlanChecklistItem[] oldChecklist,
        PlanChecklistItem oldItem,
        PlanChecklistItem newItem,
        MutationContext context)
        : base(plan, oldChecklist, plan.Checklist, context)
    {
        OldItem = oldItem;
        NewItem = newItem;
    }

    public PlanChecklistItem OldItem { get; }
    public PlanChecklistItem NewItem { get; }
}

public sealed record PlanAgreed : WorkDomainEvent
{
    public PlanAgreed(
        Plan plan,
        PlanStatus oldStatus,
        int? previousAgreedRevision,
        WorkActorId? previousAgreedBy,
        DateTimeOffset? previousAgreedAt,
        MutationContext context)
        : base(plan.Id.Value, nameof(Plan), context.ActorId, plan.Version, context.Now)
    {
        PlanId = plan.Id;
        OldStatus = oldStatus;
        NewStatus = plan.Status;
        PreviousAgreedRevision = previousAgreedRevision;
        PreviousAgreedBy = previousAgreedBy;
        PreviousAgreedAt = previousAgreedAt;
        AgreedRevision = plan.AgreedRevision!.Value;
        AgreedBy = plan.AgreedBy!.Value;
        AgreedAt = plan.AgreedAt!.Value;
    }

    public PlanId PlanId { get; }
    public PlanStatus OldStatus { get; }
    public PlanStatus NewStatus { get; }
    public int? PreviousAgreedRevision { get; }
    public WorkActorId? PreviousAgreedBy { get; }
    public DateTimeOffset? PreviousAgreedAt { get; }
    public int AgreedRevision { get; }
    public WorkActorId AgreedBy { get; }
    public DateTimeOffset AgreedAt { get; }
}

public sealed record PlanAgreementWithdrawn : WorkDomainEvent
{
    public PlanAgreementWithdrawn(
        Plan plan,
        int previousAgreedRevision,
        WorkActorId previousAgreedBy,
        DateTimeOffset previousAgreedAt,
        MutationContext context)
        : base(plan.Id.Value, nameof(Plan), context.ActorId, plan.Version, context.Now)
    {
        PlanId = plan.Id;
        OldStatus = PlanStatus.Agreed;
        NewStatus = plan.Status;
        PreviousAgreedRevision = previousAgreedRevision;
        PreviousAgreedBy = previousAgreedBy;
        PreviousAgreedAt = previousAgreedAt;
    }

    public PlanId PlanId { get; }
    public PlanStatus OldStatus { get; }
    public PlanStatus NewStatus { get; }
    public int PreviousAgreedRevision { get; }
    public WorkActorId PreviousAgreedBy { get; }
    public DateTimeOffset PreviousAgreedAt { get; }
}

public sealed record PlanClosed : WorkDomainEvent
{
    public PlanClosed(Plan plan, PlanStatus oldStatus, MutationContext context)
        : base(plan.Id.Value, nameof(Plan), context.ActorId, plan.Version, context.Now)
    {
        PlanId = plan.Id;
        OldStatus = oldStatus;
        NewStatus = plan.Status;
        AgreedRevision = plan.AgreedRevision;
        AgreedBy = plan.AgreedBy;
        AgreedAt = plan.AgreedAt;
    }

    public PlanId PlanId { get; }
    public PlanStatus OldStatus { get; }
    public PlanStatus NewStatus { get; }
    public int? AgreedRevision { get; }
    public WorkActorId? AgreedBy { get; }
    public DateTimeOffset? AgreedAt { get; }
}

public sealed record PlanAbandoned : WorkDomainEvent
{
    public PlanAbandoned(Plan plan, PlanStatus oldStatus, MutationContext context)
        : base(plan.Id.Value, nameof(Plan), context.ActorId, plan.Version, context.Now)
    {
        PlanId = plan.Id;
        OldStatus = oldStatus;
        NewStatus = plan.Status;
        AgreedRevision = plan.AgreedRevision;
        AgreedBy = plan.AgreedBy;
        AgreedAt = plan.AgreedAt;
    }

    public PlanId PlanId { get; }
    public PlanStatus OldStatus { get; }
    public PlanStatus NewStatus { get; }
    public int? AgreedRevision { get; }
    public WorkActorId? AgreedBy { get; }
    public DateTimeOffset? AgreedAt { get; }
}
