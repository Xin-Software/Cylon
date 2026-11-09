using System.Text.Json;
using Cylon.Domain;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Plans;

public class PlanMutationTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void SetTitleAndBody_IncreaseContentRevisionAndEmitOldAndNewSnapshots()
    {
        var plan = NewPlan();
        var titleEvent = Assert.IsType<PlanTitleChanged>(
            Assert.Single(plan.SetTitle(1, "New title", Context).ToValueOrThrow().Item2));
        var bodyEvent = Assert.IsType<PlanBodyChanged>(
            Assert.Single(plan.SetBody(2, "New body", Context).ToValueOrThrow().Item2));

        Assert.Equal("Original title", titleEvent.OldTitle);
        Assert.Equal("New title", titleEvent.NewTitle);
        Assert.Equal(1, titleEvent.PreviousRevision);
        Assert.Equal(2, titleEvent.Revision);
        Assert.Equal(plan.Id, titleEvent.PlanId);
        Assert.Equal(2, titleEvent.Version);
        Assert.Equal(Context.ActorId, titleEvent.ActorId);
        Assert.Equal(Context.Now, titleEvent.OccurredAtUtc);
        Assert.Equal("Original body", bodyEvent.OldBody);
        Assert.Equal("New body", bodyEvent.NewBody);
        Assert.Equal(2, bodyEvent.PreviousRevision);
        Assert.Equal(3, bodyEvent.Revision);
        Assert.Equal(plan.Id, bodyEvent.PlanId);
        Assert.Equal(2, bodyEvent.Version);
        Assert.Equal(Context.ActorId, bodyEvent.ActorId);
        Assert.Equal(Context.Now, bodyEvent.OccurredAtUtc);
        Assert.Equal("New title", plan.Title);
        Assert.Equal("New body", plan.Body);
        Assert.Equal(3, plan.Revision);
        Assert.Equal(2, plan.Version);
        Assert.Equal(Context.Now, plan.UpdatedAt);
    }

    [Fact]
    public void ContentEdits_WithStaleRevisionFailWithoutChangingStateOrEvents()
    {
        var plan = NewPlan();
        plan.SetTitle(1, "First edit", Context).ToValueOrThrow();
        var before = JsonSerializer.Serialize(plan);

        var result = plan.SetBody(1, "Stale edit", Context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Equal(before, JsonSerializer.Serialize(plan));
    }

    [Fact]
    public void ContentNoOps_PreserveRevisionVersionTimestampAndEvents()
    {
        var plan = NewPlan();
        var result = plan.SetTitle(1, plan.Title, Context);

        Assert.True(result.IsSuccess);
        Assert.Same(plan, result.Value.Item1);
        Assert.Empty(result.Value.Item2);
        Assert.Equal(1, plan.Revision);
        Assert.Equal(1, plan.Version);
        Assert.Null(plan.UpdatedAt);
    }

    [Fact]
    public void ContentEdits_OnRehydratedPlanSeparateAggregateVersionFromRevision()
    {
        var plan = Plan.New(Id(1), "Title", "Body", [], PlanStatus.Draft, 7, 3,
            null, null, null, Context.Now.AddDays(-1), Context.Now.AddHours(-1)).ToValueOrThrow();

        plan.SetBody(3, "Changed body", Context).ToValueOrThrow();
        plan.SetBody(4, "Changed again", Context with { Now = Context.Now.AddMinutes(1) }).ToValueOrThrow();

        Assert.Equal(8, plan.Version);
        Assert.Equal(5, plan.Revision);
        Assert.Equal(Context.Now.AddMinutes(1), plan.UpdatedAt);
    }

    [Fact]
    public void ContentEdits_WithInvalidValuesFailAtomically()
    {
        var plan = NewPlan();
        var before = JsonSerializer.Serialize(plan);

        Assert.True(plan.SetTitle(1, " ", Context).IsFailure);
        Assert.True(plan.SetBody(1, null!, Context).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(plan));
    }

    [Fact]
    public void ContentEdits_WithInvalidContextOrBackwardsTimeFailAtomically()
    {
        var plan = NewPlan();
        var before = JsonSerializer.Serialize(plan);

        Assert.True(plan.SetTitle(1, "Changed", Context with { ActorId = default }).IsFailure);
        Assert.True(plan.SetBody(1, "Changed", Context with { Now = plan.CreatedAt.AddTicks(-1) }).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(plan));
    }

    private static Plan NewPlan() =>
        Plan.New(Id(1), "Original title", "Original body", [], PlanStatus.Draft, 1, 1,
            null, null, null, Context.Now.AddDays(-1), null).ToValueOrThrow();

    private static PlanId Id(int value) => new(Guid.Parse(
        $"00000000-0000-0000-0000-{value:000000000000}"));
}
