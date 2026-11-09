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

    internal static ValidationError? ValidateContext(MutationContext? context, Plan? plan = null)
    {
        if (context is null)
            return Error.Validation("A mutation context is required.");
        if (context.ActorId.Value == Guid.Empty)
            return Error.Validation("The mutation actor ID must not be empty.");
        if (context.Now == default)
            return Error.Validation("The mutation time must not be default.");
        if (plan is not null && context.Now < (plan.UpdatedAt ?? plan.CreatedAt))
            return Error.Validation("The mutation time must not precede the latest plan change.");
        if (plan?.Status is PlanStatus.Closed or PlanStatus.Abandoned)
            return Error.Validation($"Cannot edit a {plan.Status} plan.");
        return null;
    }

    private static ValidationError? ValidateRevision(Plan plan, int expectedRevision) =>
        expectedRevision == plan.Revision
            ? null
            : Error.Validation(
                $"Plan revision conflict: expected {expectedRevision}, current {plan.Revision}.");
}
