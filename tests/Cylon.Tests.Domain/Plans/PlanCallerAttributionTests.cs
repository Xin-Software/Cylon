using Cylon.Domain;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Plans;

public sealed class PlanCallerAttributionTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void Create_StoresCallerAttributionWithoutLegacyActorIdentity(AttributionKind kind)
    {
        var (attribution, context) = CallerContext(kind);
        var result = PlanMutations.Create("Plan", "Body", context);

        Assert.True(result.IsSuccess);
        var (plan, events) = result.Value;

        Assert.Equal("Plan", plan.Title);
        Assert.Equal(Now, plan.CreatedAt);
        var created = Assert.IsAssignableFrom<WorkDomainEvent>(Assert.Single(events));
        Assert.Null(created.ActorId);
        Assert.Equal(attribution, created.Attribution);
    }

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void ContentMutations_StoreCallerAttributionWithoutLegacyActorIdentity(AttributionKind kind)
    {
        var (attribution, context) = CallerContext(kind);
        var firstId = ChecklistId(1);
        var secondId = ChecklistId(2);
        var first = PlanChecklistItem.New(firstId, "First", false).ToValueOrThrow();
        var second = PlanChecklistItem.New(secondId, "Second", false).ToValueOrThrow();
        var results = new[]
        {
            NewPlan([first, second]).SetTitle(1, "Changed", context),
            NewPlan([first, second]).SetBody(1, "Changed", context),
            NewPlan([first, second]).AddChecklistItem(1, ChecklistId(3), "Third", context),
            NewPlan([first, second]).EditChecklistItem(1, firstId, "Edited", context),
            NewPlan([first, second]).RemoveChecklistItem(1, secondId, context),
            NewPlan([first, second]).ReorderChecklist(1, [secondId, firstId], context),
            NewPlan([first, second]).SetChecklistItemChecked(1, firstId, true, context)
        };

        foreach (var result in results)
        {
            Assert.True(result.IsSuccess);
            var change = Assert.IsAssignableFrom<WorkDomainEvent>(Assert.Single(result.Value.Item2));
            Assert.Null(change.ActorId);
            Assert.Equal(attribution, change.Attribution);
            Assert.Equal(Now, change.OccurredAtUtc);
        }
    }

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void TerminalMutations_StoreCallerAttributionAndKeepStateGuards(AttributionKind kind)
    {
        var (attribution, context) = CallerContext(kind);
        var closed = NewPlan();
        var abandoned = NewPlan();
        var closeResult = closed.Close(1, context);
        var abandonResult = abandoned.Abandon(1, context);

        Assert.True(closeResult.IsSuccess);
        Assert.True(abandonResult.IsSuccess);
        var closeEvent = Assert.IsAssignableFrom<WorkDomainEvent>(Assert.Single(closeResult.Value.Item2));
        var abandonEvent = Assert.IsAssignableFrom<WorkDomainEvent>(Assert.Single(abandonResult.Value.Item2));

        Assert.Null(closeEvent.ActorId);
        Assert.Equal(attribution, closeEvent.Attribution);
        Assert.Null(abandonEvent.ActorId);
        Assert.Equal(attribution, abandonEvent.Attribution);
        Assert.True(NewPlan().SetTitle(2, "Stale", context).IsFailure);

        closed.Close(1, context with { Now = Now.AddMinutes(1) });
        Assert.True(closed.SetBody(1, "Terminal", context with { Now = Now.AddMinutes(2) }).IsFailure);
        Assert.True(NewPlan().Close(1, context with { Now = Now.AddTicks(-1) }).IsFailure);
    }

    private static (CallerAttribution Attribution, MutationContext Context) CallerContext(
        AttributionKind kind)
    {
        var attribution = CallerAttribution.CreateCaller(kind, "plan caller").ToValueOrThrow();
        return (attribution, MutationContext.ForCaller(attribution, Now));
    }

    private static Plan NewPlan(PlanChecklistItem[]? checklist = null) =>
        Plan.New(
            new PlanId(Guid.NewGuid()),
            "Plan",
            "Body",
            checklist ?? [],
            PlanStatus.Draft,
            1,
            1,
            null,
            null,
            null,
            Now,
            null).ToValueOrThrow();

    private static PlanChecklistItemId ChecklistId(int value) => new(Guid.Parse(
        $"00000000-0000-0000-0000-{value:000000000000}"));
}
