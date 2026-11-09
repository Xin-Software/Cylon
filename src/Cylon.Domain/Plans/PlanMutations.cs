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
}
