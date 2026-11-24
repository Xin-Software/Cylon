using Cylon.Domain.WorkActors;

namespace Cylon.Domain.Plans;

public static class PlanMutations
{
    public static Result<(Plan, Event[])> Create(string title, string body, MutationContext context)
    {
        var contextError = ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(Plan, Event[])>();

        var result = Plan.New(new PlanId(GuidFactory.New()), title, body, [], PlanStatus.Draft,
            1, 1, null, null, null, context.Now, null);
        if (!result.IsSuccessGetValue(out var plan))
            return result.Error.ToFailureResult<(Plan, Event[])>();

        Event[] events = [new PlanCreated(plan, context)];
        return (plan, events).ToResult();
    }

    public static Result<(Plan, Event[])> SetTitle(
        this Plan plan, int expectedRevision, string title, MutationContext context)
    {
        var contextError = ValidateContext(context, plan);
        if (contextError is not null)
            return contextError.ToFailureResult<(Plan, Event[])>();
        var revisionError = ValidateRevision(plan, expectedRevision);
        if (revisionError is not null)
            return revisionError.ToFailureResult<(Plan, Event[])>();
        if (string.IsNullOrWhiteSpace(title))
            return Error.Validation("A plan title must not be blank.")
                .ToFailureResult<(Plan, Event[])>();
        if (string.Equals(plan.Title, title, StringComparison.Ordinal))
            return (plan, Array.Empty<Event>()).ToResult();
        if (plan.Revision == int.MaxValue)
            return Error.Validation("The plan revision cannot be increased further.")
                .ToFailureResult<(Plan, Event[])>();

        var previousTitle = plan.Title;
        var commit = plan.CommitState(plan.CurrentState with
        {
            Title = title,
            Revision = plan.Revision + 1,
            UpdatedAt = context.Now
        });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(Plan, Event[])>();

        Event[] events = [new PlanTitleChanged(plan, previousTitle, context)];
        return (plan, events).ToResult();
    }

    public static Result<(Plan, Event[])> SetBody(
        this Plan plan, int expectedRevision, string body, MutationContext context)
    {
        var contextError = ValidateContext(context, plan);
        if (contextError is not null)
            return contextError.ToFailureResult<(Plan, Event[])>();
        var revisionError = ValidateRevision(plan, expectedRevision);
        if (revisionError is not null)
            return revisionError.ToFailureResult<(Plan, Event[])>();
        if (body is null)
            return Error.Validation("A plan body is required.")
                .ToFailureResult<(Plan, Event[])>();
        if (string.Equals(plan.Body, body, StringComparison.Ordinal))
            return (plan, Array.Empty<Event>()).ToResult();
        if (plan.Revision == int.MaxValue)
            return Error.Validation("The plan revision cannot be increased further.")
                .ToFailureResult<(Plan, Event[])>();

        var previousBody = plan.Body;
        var commit = plan.CommitState(plan.CurrentState with
        {
            Body = body,
            Revision = plan.Revision + 1,
            UpdatedAt = context.Now
        });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(Plan, Event[])>();

        Event[] events = [new PlanBodyChanged(plan, previousBody, context)];
        return (plan, events).ToResult();
    }

    public static Result<(Plan, Event[])> AddChecklistItem(
        this Plan plan, int expectedRevision, PlanChecklistItemId id, string text, MutationContext context)
    {
        var error = ValidateMutation(plan, expectedRevision, context);
        if (error is not null)
            return error.ToFailureResult<(Plan, Event[])>();
        var create = PlanChecklistItem.New(id, text, false);
        if (!create.IsSuccessGetValue(out var added))
            return create.Error.ToFailureResult<(Plan, Event[])>();
        if (plan.Checklist.Any(item => item.Id == id))
            return Error.Validation("Checklist item IDs must be unique.")
                .ToFailureResult<(Plan, Event[])>();

        var oldChecklist = plan.Checklist;
        var nextChecklist = oldChecklist.Append(added).ToArray();
        return CommitChecklist(plan, nextChecklist, context,
            () => new PlanChecklistItemAdded(plan, oldChecklist, added, context));
    }

    public static Result<(Plan, Event[])> EditChecklistItem(
        this Plan plan, int expectedRevision, PlanChecklistItemId id, string text, MutationContext context)
    {
        var error = ValidateMutation(plan, expectedRevision, context);
        if (error is not null)
            return error.ToFailureResult<(Plan, Event[])>();
        if (id.Value == Guid.Empty || string.IsNullOrWhiteSpace(text))
            return Error.Validation("A checklist item requires a nonempty ID and nonblank text.")
                .ToFailureResult<(Plan, Event[])>();

        var oldChecklist = plan.Checklist;
        var index = Array.FindIndex(oldChecklist, item => item.Id == id);
        if (index < 0)
            return Error.Validation("The checklist item does not exist.")
                .ToFailureResult<(Plan, Event[])>();
        var oldItem = oldChecklist[index];
        if (string.Equals(oldItem.Text, text, StringComparison.Ordinal))
            return (plan, Array.Empty<Event>()).ToResult();
        var create = PlanChecklistItem.New(id, text, oldItem.IsChecked);
        if (!create.IsSuccessGetValue(out var newItem))
            return create.Error.ToFailureResult<(Plan, Event[])>();
        var nextChecklist = oldChecklist.ToArray();
        nextChecklist[index] = newItem;
        return CommitChecklist(plan, nextChecklist, context,
            () => new PlanChecklistItemEdited(plan, oldChecklist, oldItem, newItem, context));
    }

    public static Result<(Plan, Event[])> RemoveChecklistItem(
        this Plan plan, int expectedRevision, PlanChecklistItemId id, MutationContext context)
    {
        var error = ValidateMutation(plan, expectedRevision, context);
        if (error is not null)
            return error.ToFailureResult<(Plan, Event[])>();
        if (id.Value == Guid.Empty)
            return Error.Validation("A checklist item ID must not be empty.")
                .ToFailureResult<(Plan, Event[])>();

        var oldChecklist = plan.Checklist;
        var index = Array.FindIndex(oldChecklist, item => item.Id == id);
        if (index < 0)
            return Error.Validation("The checklist item does not exist.")
                .ToFailureResult<(Plan, Event[])>();
        var removed = oldChecklist[index];
        var nextChecklist = oldChecklist.Where(item => item.Id != id).ToArray();
        return CommitChecklist(plan, nextChecklist, context,
            () => new PlanChecklistItemRemoved(plan, oldChecklist, removed, context));
    }

    public static Result<(Plan, Event[])> ReorderChecklist(
        this Plan plan,
        int expectedRevision,
        IEnumerable<PlanChecklistItemId> orderedIds,
        MutationContext context)
    {
        var error = ValidateMutation(plan, expectedRevision, context);
        if (error is not null)
            return error.ToFailureResult<(Plan, Event[])>();
        if (orderedIds is null)
            return Error.Validation("A complete checklist order is required.")
                .ToFailureResult<(Plan, Event[])>();

        var ids = orderedIds.ToArray();
        var oldChecklist = plan.Checklist;
        if (ids.Any(id => id.Value == Guid.Empty)
            || ids.Length != oldChecklist.Length
            || ids.Distinct().Count() != ids.Length
            || !ids.ToHashSet().SetEquals(oldChecklist.Select(item => item.Id)))
            return Error.Validation("The checklist order must contain every item ID exactly once.")
                .ToFailureResult<(Plan, Event[])>();
        var itemsById = oldChecklist.ToDictionary(item => item.Id);
        var nextChecklist = ids.Select(id => itemsById[id]).ToArray();
        return CommitChecklist(plan, nextChecklist, context,
            () => new PlanChecklistReordered(plan, oldChecklist, nextChecklist, context));
    }

    public static Result<(Plan, Event[])> SetChecklistItemChecked(
        this Plan plan, int expectedRevision, PlanChecklistItemId id, bool isChecked, MutationContext context)
    {
        var error = ValidateMutation(plan, expectedRevision, context);
        if (error is not null)
            return error.ToFailureResult<(Plan, Event[])>();
        if (id.Value == Guid.Empty)
            return Error.Validation("A checklist item ID must not be empty.")
                .ToFailureResult<(Plan, Event[])>();

        var oldChecklist = plan.Checklist;
        var index = Array.FindIndex(oldChecklist, item => item.Id == id);
        if (index < 0)
            return Error.Validation("The checklist item does not exist.")
                .ToFailureResult<(Plan, Event[])>();
        var oldItem = oldChecklist[index];
        if (oldItem.IsChecked == isChecked)
            return (plan, Array.Empty<Event>()).ToResult();
        var create = PlanChecklistItem.New(oldItem.Id, oldItem.Text, isChecked);
        if (!create.IsSuccessGetValue(out var newItem))
            return create.Error.ToFailureResult<(Plan, Event[])>();
        var nextChecklist = oldChecklist.ToArray();
        nextChecklist[index] = newItem;
        return CommitChecklist(plan, nextChecklist, context,
            () => new PlanChecklistItemCheckChanged(plan, oldChecklist, oldItem, newItem, context),
            incrementsRevision: false);
    }

    public static Result<(Plan, Event[])> Agree(
        this Plan plan, int expectedRevision, MutationContext context)
    {
        var error = ValidateMutation(plan, expectedRevision, context);
        if (error is not null)
            return error.ToFailureResult<(Plan, Event[])>();
        if (plan.Status == PlanStatus.Agreed && plan.AgreedRevision == plan.Revision)
            return (plan, Array.Empty<Event>()).ToResult();

        var oldStatus = plan.Status;
        var oldAgreedRevision = plan.AgreedRevision;
        var oldAgreedBy = plan.AgreedBy;
        var oldAgreedAt = plan.AgreedAt;
        var commit = plan.CommitState(plan.CurrentState with
        {
            Status = PlanStatus.Agreed,
            AgreedRevision = plan.Revision,
            AgreedBy = context.LegacyActorId,
            AgreedAt = context.Now,
            AgreementAttribution = context.Attribution,
            UpdatedAt = context.Now
        });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(Plan, Event[])>();

        Event[] events =
        [
            new PlanAgreed(plan, oldStatus, oldAgreedRevision, oldAgreedBy, oldAgreedAt, context)
        ];
        return (plan, events).ToResult();
    }

    // These overloads preserve handlers that still pass configured actors.
    public static Result<(Plan, Event[])> Agree(
        this Plan plan, int expectedRevision, WorkActor actor, MutationContext context) =>
        Agree(plan, expectedRevision, context);

    public static Result<(Plan, Event[])> WithdrawAgreement(
        this Plan plan, int expectedRevision, MutationContext context)
    {
        var error = ValidateMutation(plan, expectedRevision, context);
        if (error is not null)
            return error.ToFailureResult<(Plan, Event[])>();
        if (plan.Status != PlanStatus.Agreed)
            return Error.Validation("Only an agreed plan can withdraw agreement.")
                .ToFailureResult<(Plan, Event[])>();

        var previousRevision = plan.AgreedRevision!.Value;
        var previousActor = plan.AgreedBy;
        var previousAt = plan.AgreedAt!.Value;
        var commit = plan.CommitState(plan.CurrentState with
        {
            Status = PlanStatus.Draft,
            AgreedRevision = null,
            AgreedBy = null,
            AgreedAt = null,
            AgreementAttribution = null,
            UpdatedAt = context.Now
        });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(Plan, Event[])>();

        Event[] events =
        [
            new PlanAgreementWithdrawn(plan, previousRevision, previousActor, previousAt, context)
        ];
        return (plan, events).ToResult();
    }

    public static Result<(Plan, Event[])> WithdrawAgreement(
        this Plan plan, int expectedRevision, WorkActor actor, MutationContext context) =>
        WithdrawAgreement(plan, expectedRevision, context);

    public static Result<(Plan, Event[])> Close(
        this Plan plan, int expectedRevision, MutationContext context) =>
        ChangeTerminalStatus(plan, expectedRevision, PlanStatus.Closed, context);

    public static Result<(Plan, Event[])> Abandon(
        this Plan plan, int expectedRevision, MutationContext context) =>
        ChangeTerminalStatus(plan, expectedRevision, PlanStatus.Abandoned, context);

    internal static ValidationError? ValidateContext(
        MutationContext? context, Plan? plan = null)
    {
        if (context is null)
            return Error.Validation("A mutation context is required.");
        if (context.LegacyActorId?.Value == Guid.Empty)
            return Error.Validation("The mutation actor ID must not be empty.");
        if (context.LegacyActorId is null
            && context.Attribution is null)
            return Error.Validation("A mutation actor or caller attribution is required.");
        if (context.Now == default)
            return Error.Validation("The mutation time must not be default.");
        if (plan is not null && context.Now < (plan.UpdatedAt ?? plan.CreatedAt))
            return Error.Validation("The mutation time must not precede the latest plan change.");
        if (plan?.Status is PlanStatus.Closed or PlanStatus.Abandoned)
            return Error.Validation($"Cannot edit a {plan.Status} plan.");
        return null;
    }

    private static ValidationError? ValidateMutation(
        Plan plan, int expectedRevision, MutationContext context)
    {
        var contextError = ValidateContext(context, plan);
        return contextError ?? ValidateRevision(plan, expectedRevision);
    }

    private static Result<(Plan, Event[])> ChangeTerminalStatus(
        Plan plan, int expectedRevision, PlanStatus status, MutationContext context)
    {
        var contextError = ValidateContext(context, plan);
        if (contextError is not null)
            return contextError.ToFailureResult<(Plan, Event[])>();
        var revisionError = ValidateRevision(plan, expectedRevision);
        if (revisionError is not null)
            return revisionError.ToFailureResult<(Plan, Event[])>();

        var oldStatus = plan.Status;
        var commit = plan.CommitState(plan.CurrentState with { Status = status, UpdatedAt = context.Now });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(Plan, Event[])>();

        Event[] events = status == PlanStatus.Closed
            ? [new PlanClosed(plan, oldStatus, context)]
            : [new PlanAbandoned(plan, oldStatus, context)];
        return (plan, events).ToResult();
    }

    private static Result<(Plan, Event[])> CommitChecklist(
        Plan plan,
        PlanChecklistItem[] nextChecklist,
        MutationContext context,
        Func<Event> createEvent,
        bool incrementsRevision = true)
    {
        if (plan.Checklist.SequenceEqual(nextChecklist))
            return (plan, Array.Empty<Event>()).ToResult();
        if (incrementsRevision && plan.Revision == int.MaxValue)
            return Error.Validation("The plan revision cannot be increased further.")
                .ToFailureResult<(Plan, Event[])>();

        var commit = plan.CommitState(plan.CurrentState with
        {
            Checklist = nextChecklist,
            Revision = incrementsRevision ? plan.Revision + 1 : plan.Revision,
            UpdatedAt = context.Now
        });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(Plan, Event[])>();
        Event[] events = [createEvent()];
        return (plan, events).ToResult();
    }

    private static ValidationError? ValidateRevision(Plan plan, int expectedRevision) =>
        expectedRevision == plan.Revision
            ? null
            : Error.Validation(
                $"Plan revision conflict: expected {expectedRevision}, current {plan.Revision}.");
}
