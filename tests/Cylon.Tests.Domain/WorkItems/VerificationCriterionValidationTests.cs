using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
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
        var criterion = VerificationCriterion.New(
            new VerificationCriterionId(Guid.NewGuid()), "Verify the result", method).ToValueOrThrow();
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
    public void FactoryRejectsInvalidCriterionContent(string? description, VerificationMethod method)
    {
        var result = VerificationCriterion.New(new VerificationCriterionId(Guid.NewGuid()), description!, method);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value);
    }

    [Fact]
    public void FactoryRejectsEmptyCriterionIdentity()
    {
        var result = VerificationCriterion.New(default, "Verify the result", VerificationMethod.Manual);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
    }

    private static Result<WorkItem> New(VerificationCriterion[] criteria) =>
        WorkItem.New(new WorkItemId(Guid.NewGuid()), null, "Title", "Description", 1,
            WorkItemStatus.Backlog, WorkItemKind.General, [], criteria,
            Context.Now.AddDays(-1), null, null, 0);
}
