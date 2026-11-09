using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using System.Text.Json;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkItems;

public class VerificationCriterionValidationTests
{
    private static readonly MutationContext Context = new(new WorkActorId(Guid.NewGuid()),
        new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(VerificationMethod.Manual)]
    [InlineData(VerificationMethod.Automated)]
    [InlineData(VerificationMethod.AgentReview)]
    public void ItemBoundaries_AcceptDefinedVerificationMethods(VerificationMethod method)
    {
        var criterion = new VerificationCriterion
        {
            Id = new VerificationCriterionId(Guid.NewGuid()),
            Description = "Verify the result",
            VerificationMethod = method
        };
        Assert.True(New([criterion]).IsSuccess);
        Assert.True(WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [], [criterion], new WorkItemDependencyGraph([]), Context).IsSuccess);
        Assert.True(New([]).ToValueOrThrow().SetVerificationCriteria([criterion], Context).IsSuccess);
    }

    [Theory]
    [InlineData(null, VerificationMethod.Manual)]
    [InlineData("", VerificationMethod.Automated)]
    [InlineData(" ", VerificationMethod.AgentReview)]
    [InlineData("Description", (VerificationMethod)0)]
    [InlineData("Description", (VerificationMethod)99)]
    public void ItemBoundaries_RejectInvalidCriterionContentWithoutMutation(
        string? description, VerificationMethod method)
    {
        var criterion = new VerificationCriterion
        {
            Id = new VerificationCriterionId(Guid.NewGuid()),
            Description = description!,
            VerificationMethod = method
        };
        var hydration = New([criterion]);
        Assert.True(hydration.IsFailure);
        Assert.IsType<ValidationError>(hydration.Error);
        Assert.Null(hydration.Value);

        var creation = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [], [criterion], new WorkItemDependencyGraph([]), Context);
        Assert.True(creation.IsFailure);
        Assert.IsType<ValidationError>(creation.Error);
        Assert.Null(creation.Value.Item1);
        Assert.Null(creation.Value.Item2);

        var item = New([]).ToValueOrThrow();
        var before = JsonSerializer.Serialize(item);
        var change = item.SetVerificationCriteria([criterion], Context);
        Assert.True(change.IsFailure);
        Assert.IsType<ValidationError>(change.Error);
        Assert.Null(change.Value.Item1);
        Assert.Null(change.Value.Item2);
        Assert.Equal(before, JsonSerializer.Serialize(item));
    }

    private static Result<WorkItem> New(VerificationCriterion[] criteria) =>
        WorkItem.New(new WorkItemId(Guid.NewGuid()), null, "Title", "Description", 1,
            WorkItemStatus.Backlog, WorkItemKind.General, [], criteria,
            Context.Now.AddDays(-1), null, null, 0);
}
