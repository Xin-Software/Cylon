using System.Text.Json;
using Cylon.Domain;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Plans;

public class PlanChecklistTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void ChecklistOperations_AddEditCheckReorderAndRemoveWithSnapshots()
    {
        var plan = NewPlan([Item(1, "First"), Item(2, "Second")]);

        var added = plan.AddChecklistItem(1, Id(3), "Third", Context).ToValueOrThrow();
        var edited = plan.EditChecklistItem(2, Id(3), "Updated third", Context).ToValueOrThrow();
        var checkedItem = plan.SetChecklistItemChecked(3, Id(1), true, Context).ToValueOrThrow();
        var reordered = plan.ReorderChecklist(3, [Id(3), Id(1), Id(2)], Context).ToValueOrThrow();
        var removed = plan.RemoveChecklistItem(4, Id(2), Context).ToValueOrThrow();

        Assert.IsType<PlanChecklistItemAdded>(Assert.Single(added.Item2));
        Assert.IsType<PlanChecklistItemEdited>(Assert.Single(edited.Item2));
        Assert.IsType<PlanChecklistItemCheckChanged>(Assert.Single(checkedItem.Item2));
        Assert.IsType<PlanChecklistReordered>(Assert.Single(reordered.Item2));
        Assert.IsType<PlanChecklistItemRemoved>(Assert.Single(removed.Item2));
        Assert.Equal([Id(3), Id(1)], plan.Checklist.Select(item => item.Id));
        Assert.Equal("Updated third", plan.Checklist[0].Text);
        Assert.True(plan.Checklist[1].IsChecked);
        Assert.Equal(5, plan.Revision);
        Assert.Equal(2, plan.Version);
    }

    [Fact]
    public void ChecklistProgressChanges_KeepContentRevisionAndRecordCurrentRevisionInEvent()
    {
        var plan = NewPlan([Item(1, "First")]);

        var changed = plan.SetChecklistItemChecked(1, Id(1), true, Context).ToValueOrThrow();

        var checkEvent = Assert.IsType<PlanChecklistItemCheckChanged>(Assert.Single(changed.Item2));
        Assert.True(plan.Checklist[0].IsChecked);
        Assert.Equal(1, checkEvent.PreviousRevision);
        Assert.Equal(1, checkEvent.Revision);
        Assert.Equal(2, checkEvent.Version);
        Assert.Equal(1, plan.Revision);
        Assert.Equal(2, plan.Version);
        Assert.Equal(Context.Now, plan.UpdatedAt);
    }

    [Fact]
    public void ChecklistEvents_KeepIndependentOldAndNewSnapshots()
    {
        var plan = NewPlan([Item(1, "First")]);
        var result = plan.AddChecklistItem(1, Id(2), "Second", Context).ToValueOrThrow();
        var added = Assert.IsType<PlanChecklistItemAdded>(Assert.Single(result.Item2));
        var oldItems = added.OldChecklist;
        var newItems = added.NewChecklist;
        oldItems[0] = Item(9, "Changed outside event");
        newItems[0] = Item(8, "Changed outside event");

        Assert.Equal("First", Assert.Single(added.OldChecklist).Text);
        Assert.Equal([Id(1), Id(2)], added.NewChecklist.Select(item => item.Id));
        Assert.Equal([Id(1), Id(2)], plan.Checklist.Select(item => item.Id));
    }

    [Fact]
    public void ChecklistCollections_CopyInputsAndPublicValues()
    {
        var input = new[] { Item(1, "First") };
        var plan = NewPlan(input);
        input[0] = Item(9, "Changed outside plan");
        var exposed = plan.Checklist;
        exposed[0] = Item(8, "Changed through public collection");

        Assert.Equal(Item(1, "First"), Assert.Single(plan.Checklist));
    }

    [Fact]
    public void ChecklistNoOps_PreserveRevisionVersionTimestampAndEvents()
    {
        var plan = NewPlan([Item(1, "First")]);

        Assert.Empty(plan.EditChecklistItem(1, Id(1), "First", Context).ToValueOrThrow().Item2);
        Assert.Empty(plan.SetChecklistItemChecked(1, Id(1), false, Context).ToValueOrThrow().Item2);
        Assert.Empty(plan.ReorderChecklist(1, [Id(1)], Context).ToValueOrThrow().Item2);

        Assert.Equal(1, plan.Revision);
        Assert.Equal(1, plan.Version);
        Assert.Null(plan.UpdatedAt);
    }

    [Fact]
    public void ChecklistOperations_RejectStaleRevisionAndInvalidChangesAtomically()
    {
        var plan = NewPlan([Item(1, "First"), Item(2, "Second")]);
        var before = JsonSerializer.Serialize(plan);

        Assert.True(plan.AddChecklistItem(1, Id(1), "Duplicate", Context).IsFailure);
        Assert.True(plan.AddChecklistItem(1, Id(3), " ", Context).IsFailure);
        Assert.True(plan.AddChecklistItem(1, default, "Invalid ID", Context).IsFailure);
        Assert.True(plan.EditChecklistItem(1, Id(9), "Missing", Context).IsFailure);
        Assert.True(plan.RemoveChecklistItem(1, Id(9), Context).IsFailure);
        Assert.True(plan.ReorderChecklist(1, [Id(1)], Context).IsFailure);
        Assert.True(plan.ReorderChecklist(1, [Id(1), Id(1)], Context).IsFailure);
        Assert.True(plan.ReorderChecklist(1, [Id(1), Id(9)], Context).IsFailure);

        plan.AddChecklistItem(1, Id(3), "Third", Context).ToValueOrThrow();
        var afterChange = JsonSerializer.Serialize(plan);
        Assert.True(plan.RemoveChecklistItem(1, Id(2), Context).IsFailure);
        Assert.Equal(afterChange, JsonSerializer.Serialize(plan));
        Assert.NotEqual(before, afterChange);
    }

    private static Plan NewPlan(PlanChecklistItem[] checklist) =>
        Plan.New(new PlanId(Guid.Parse("00000000-0000-0000-0000-000000000100")),
            "Title", "", checklist, PlanStatus.Draft, 1, 1,
            null, null, null, Context.Now.AddDays(-1), null).ToValueOrThrow();

    private static PlanChecklistItem Item(int id, string text) => PlanChecklistItem.New(Id(id), text, false).ToValueOrThrow();

    private static PlanChecklistItemId Id(int value) => new(Guid.Parse(
        $"00000000-0000-0000-0000-{value:000000000000}"));
}
