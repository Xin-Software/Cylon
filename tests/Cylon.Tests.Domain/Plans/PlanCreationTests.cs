using Cylon.Domain;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Plans;

public class PlanCreationTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Create_WithValidValues_ReturnsDraftAndCompleteCreatedEvent()
    {
        var (plan, events) = PlanMutations.Create("Approved direction", "Plan body", Context).ToValueOrThrow();

        Assert.NotEqual(Guid.Empty, plan.Id.Value);
        Assert.Equal("Approved direction", plan.Title);
        Assert.Equal("Plan body", plan.Body);
        Assert.Empty(plan.Checklist);
        Assert.Equal(PlanStatus.Draft, plan.Status);
        Assert.Equal(1, plan.Version);
        Assert.Equal(1, plan.Revision);
        Assert.Null(plan.AgreedRevision);
        Assert.Null(plan.AgreedBy);
        Assert.Null(plan.AgreedAt);
        Assert.Equal(Context.Now, plan.CreatedAt);
        Assert.Null(plan.UpdatedAt);

        var created = Assert.IsType<PlanCreated>(Assert.Single(events));
        Assert.Equal(plan.Id, created.PlanId);
        Assert.Equal(plan.Title, created.Title);
        Assert.Equal(plan.Body, created.Body);
        Assert.Empty(created.Checklist);
        Assert.Equal(plan.Status, created.Status);
        Assert.Equal(plan.Version, created.Version);
        Assert.Equal(plan.Revision, created.Revision);
        Assert.Equal(Context.ActorId, created.ActorId);
        Assert.Equal(Context.Now, created.OccurredAtUtc);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Create_WithBlankTitle_ReturnsValidationError(string? title)
    {
        var result = PlanMutations.Create(title!, "", Context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void Create_WithInvalidContext_ReturnsValidationError()
    {
        var result = PlanMutations.Create("Title", "", Context with { ActorId = default });

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void New_RejectsInvalidIdentityRevisionAgreementAndTimestamps()
    {
        var valid = Plan.New(
            Id(1), "Title", "", [], PlanStatus.Draft, 0, 1, null, null, null,
            Context.Now, null);

        Assert.True(valid.IsSuccess);
        Assert.True(Plan.New(default, "Title", "", [], PlanStatus.Draft, 0, 1,
            null, null, null, Context.Now, null).IsFailure);
        Assert.True(Plan.New(Id(1), "Title", "", [], PlanStatus.Draft, 0, 0,
            null, null, null, Context.Now, null).IsFailure);
        Assert.True(Plan.New(Id(1), "Title", "", [], PlanStatus.Agreed, 0, 1,
            null, null, null, Context.Now, null).IsFailure);
        Assert.True(Plan.New(Id(1), "Title", "", [], PlanStatus.Draft, 0, 1,
            null, null, null, default, null).IsFailure);
        Assert.True(Plan.New(Id(1), "Title", "", [], PlanStatus.Draft, 0, 1,
            null, null, null, Context.Now, Context.Now.AddTicks(-1)).IsFailure);
    }

    [Fact]
    public void New_RejectsMalformedChecklistAndInconsistentAgreementSnapshots()
    {
        var first = PlanChecklistItem.New(ChecklistId(1), "First", false).ToValueOrThrow();
        Assert.True(Plan.New(Id(1), "Title", "", [null!],
            PlanStatus.Draft, 0, 1, null, null, null, Context.Now, null).IsFailure);
        Assert.True(Plan.New(Id(1), "Title", "", [first, first],
            PlanStatus.Draft, 0, 1, null, null, null, Context.Now, null).IsFailure);
        Assert.IsType<ValidationError>(PlanChecklistItem.New(ChecklistId(1), " ", false).Error);
        Assert.IsType<ValidationError>(PlanChecklistItem.New(default, "Missing ID", false).Error);
        Assert.True(Plan.New(Id(1), "Title", "", [], PlanStatus.Agreed, 0, 2,
            3, new WorkActorId(Guid.NewGuid()), Context.Now, Context.Now, Context.Now).IsFailure);
        Assert.True(Plan.New(Id(1), "Title", "", [], PlanStatus.Agreed, 0, 2,
            1, new WorkActorId(Guid.Empty), Context.Now, Context.Now, Context.Now).IsFailure);

        var agreed = Plan.New(Id(2), "Title", "", [], PlanStatus.Agreed, 0, 2,
            1, new WorkActorId(Guid.NewGuid()), Context.Now, Context.Now, Context.Now);
        Assert.True(agreed.IsSuccess);
    }

    [Fact]
    public void CurrentChecklistCannotBeChangedThroughAnExposedStateOrInputArray()
    {
        var item = PlanChecklistItem.New(ChecklistId(1), "Current", false).ToValueOrThrow();
        PlanChecklistItem[] source = [item];
        var plan = Plan.New(Id(1), "Plan", "", source, PlanStatus.Draft, 1, 1,
            null, null, null, Context.Now, null).ToValueOrThrow();
        source[0] = null!;
        Assert.Throws<NotSupportedException>(() => ((IList<PlanChecklistItem>)plan.CurrentState.Checklist)[0] = null!);
        Assert.Equal(item, Assert.Single(plan.Checklist));

        var changed = PlanChecklistItem.New(ChecklistId(1), "Changed", true).ToValueOrThrow();
        PlanChecklistItem[] proposal = [changed];
        Assert.True(plan.CommitState(plan.CurrentState with
        {
            Checklist = proposal, Revision = plan.Revision + 1, UpdatedAt = Context.Now
        }).IsSuccess);
        proposal[0] = null!;
        plan.Checklist[0] = null!;
        Assert.Throws<NotSupportedException>(() => ((IList<PlanChecklistItem>)plan.CurrentState.Checklist)[0] = null!);
        Assert.Equal(changed, Assert.Single(plan.Checklist));
    }

    private static PlanId Id(int value) => new(Guid.Parse(
        $"00000000-0000-0000-0000-{value:000000000000}"));

    private static PlanChecklistItemId ChecklistId(int value) => new(Guid.Parse(
        $"00000000-0000-0000-0000-{value + 100:000000000000}"));
}
