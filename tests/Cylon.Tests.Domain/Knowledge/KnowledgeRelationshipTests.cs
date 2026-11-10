using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Knowledge;

public class KnowledgeRelationshipTests
{
    private static readonly KnowledgeMutationContext Context =
        new("process:extractor", new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));
    private static readonly KnowledgeReference From = KnowledgeReference.Concept("design/widget").ToValueOrThrow();
    private static readonly KnowledgeReference To = KnowledgeReference.RepositorySource("design/widget").ToValueOrThrow();
    private static readonly KnowledgeEvidence Evidence =
        KnowledgeEvidence.New(From, 4, "The original statement.", anchor: "details", originalTarget: "../widget").ToValueOrThrow();

    [Theory]
    [InlineData(KnowledgeRelationshipOrigin.MarkdownLink, "links_to")]
    [InlineData(KnowledgeRelationshipOrigin.Provenance, "derived_from")]
    [InlineData(KnowledgeRelationshipOrigin.DirectoryContainment, "contained_in")]
    public void Create_UsesImportedDefaultsAndKeepsNamespacedEndpoints(
        KnowledgeRelationshipOrigin origin, string relation)
    {
        var (edge, events) = KnowledgeRelationshipOperations.Create(From, To, origin, Evidence, Context).ToValueOrThrow();
        var created = Assert.IsType<KnowledgeRelationshipCreated>(Assert.Single(events));

        Assert.Equal(From, edge.From);
        Assert.Equal(To, edge.To);
        Assert.NotEqual(edge.From, edge.To);
        Assert.Equal(relation, edge.Relation);
        Assert.Equal(origin, edge.Origin);
        Assert.Equal(1, edge.Revision);
        Assert.Equal(Context.Now, edge.CreatedAt);
        Assert.Same(edge, created.Relationship);
        Assert.Equal(Context.Actor, created.Actor);
        Assert.Equal(Context.Now, created.OccurredAtUtc);
    }

    [Fact]
    public void Create_AllowsUnresolvedExternalEndpointsParallelEdgesAndSelfLinks()
    {
        var external = KnowledgeReference.External("urn:unresolved:widget").ToValueOrThrow();
        var first = KnowledgeRelationshipOperations.Create(From, external,
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, Context).ToValueOrThrow().Item1;
        var parallel = KnowledgeRelationshipOperations.Create(From, external,
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, Context).ToValueOrThrow().Item1;
        var self = KnowledgeRelationshipOperations.Create(external, external,
            KnowledgeRelationshipOrigin.AuthoredAssertion, Evidence, Context, "depends_on").ToValueOrThrow().Item1;

        Assert.NotEqual(first.Id, parallel.Id);
        Assert.Equal(first.From, parallel.From);
        Assert.Equal(first.To, parallel.To);
        Assert.Equal(self.From, self.To);
        Assert.Equal("depends_on", self.Relation);
    }

    [Theory]
    [InlineData(KnowledgeRelationshipOrigin.MarkdownLink)]
    [InlineData(KnowledgeRelationshipOrigin.Provenance)]
    [InlineData(KnowledgeRelationshipOrigin.DirectoryContainment)]
    public void Create_RejectsSemanticClaimsWithImportedOrigins(KnowledgeRelationshipOrigin origin)
    {
        Assert.True(KnowledgeRelationshipOperations.Create(
            From, To, origin, Evidence, Context, "depends_on").IsFailure);
        Assert.True(KnowledgeRelationshipOperations.Create(
            From, To, origin, Evidence, Context, " LINKS_TO ").IsFailure);
    }

    [Theory]
    [InlineData(KnowledgeRelationshipOrigin.AuthoredAssertion)]
    [InlineData(KnowledgeRelationshipOrigin.InferredProposal)]
    public void Create_PreservesOpenKindsAndDistinguishesProposalProducer(KnowledgeRelationshipOrigin origin)
    {
        var edge = KnowledgeRelationshipOperations.Create(
            From, To, origin, Evidence, Context, "custom:説明 ").ToValueOrThrow().Item1;

        Assert.Equal("custom:説明 ", edge.Relation);
        Assert.Equal(origin, edge.Origin);
        Assert.True(KnowledgeRelationshipOperations.Create(From, To, origin, Evidence, Context).IsFailure);
    }

    [Fact]
    public void Create_RejectsInvalidInputs()
    {
        Assert.True(KnowledgeRelationshipOperations.Create(default, To,
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, Context).IsFailure);
        Assert.True(KnowledgeRelationshipOperations.Create(From, default,
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, Context).IsFailure);
        Assert.True(KnowledgeRelationshipOperations.Create(From, To,
            (KnowledgeRelationshipOrigin)999, Evidence, Context, "kind").IsFailure);
        Assert.True(KnowledgeRelationshipOperations.Create(From, To,
            KnowledgeRelationshipOrigin.MarkdownLink, null!, Context).IsFailure);
        Assert.True(KnowledgeRelationshipOperations.Create(From, To,
            KnowledgeRelationshipOrigin.AuthoredAssertion, Evidence, Context, " \t").IsFailure);
    }

    [Fact]
    public void Update_ReturnsReplacementAndRetainsHistoricalEvidenceAndOrigin()
    {
        var (original, creation) = KnowledgeRelationshipOperations.Create(From, To,
            KnowledgeRelationshipOrigin.InferredProposal, Evidence, Context, "depends_on").ToValueOrThrow();
        var newEvidence = KnowledgeEvidence.New(From, 5, "An author confirms the rule.", anchor: "new").ToValueOrThrow();
        var (updated, events) = original.Update(1, To, From, "implements",
            KnowledgeRelationshipOrigin.AuthoredAssertion, newEvidence,
            new KnowledgeMutationContext("human:author", Context.Now.AddMinutes(1))).ToValueOrThrow();
        var change = Assert.IsType<KnowledgeRelationshipUpdated>(Assert.Single(events));

        Assert.NotSame(original, updated);
        Assert.Equal(original.Id, updated.Id);
        Assert.Equal(1, original.Revision);
        Assert.Equal(2, updated.Revision);
        Assert.Equal(original.CreatedAt, updated.CreatedAt);
        Assert.Equal(Context.Now.AddMinutes(1), updated.UpdatedAt);
        Assert.Same(original, change.PreviousRelationship);
        Assert.Same(updated, change.Relationship);
        Assert.Same(Evidence, change.PreviousRelationship.Evidence);
        Assert.Equal(KnowledgeRelationshipOrigin.InferredProposal, change.PreviousRelationship.Origin);
        Assert.Same(original, Assert.IsType<KnowledgeRelationshipCreated>(Assert.Single(creation)).Relationship);
    }

    [Fact]
    public void Update_NoOpPreservesSnapshotAndValidatesRevisionTimeAndInputsFirst()
    {
        var original = KnowledgeRelationshipOperations.Create(From, To,
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, Context).ToValueOrThrow().Item1;
        var equalEvidence = KnowledgeEvidence.New(
            From, 4, Evidence.Context, Evidence.Anchor, originalTarget: Evidence.OriginalTarget).ToValueOrThrow();
        var (noOp, events) = original.Update(1, From, To, "links_to",
            original.Origin, equalEvidence, At(Context.Now.AddMinutes(1))).ToValueOrThrow();

        Assert.Same(original, noOp);
        Assert.Empty(events);
        Assert.Null(noOp.UpdatedAt);
        Assert.True(original.Update(0, From, To, "links_to", original.Origin, Evidence, Context).IsFailure);
        Assert.True(original.Update(1, From, To, "depends_on", original.Origin, Evidence, Context).IsFailure);
        Assert.True(original.Update(1, From, To, "links_to", original.Origin, Evidence,
            At(Context.Now.AddMinutes(-1))).IsFailure);
        Assert.True(KnowledgeRelationshipOperations.Update(
            null!, 1, From, To, "links_to", original.Origin, Evidence, Context).IsFailure);
        Assert.Equal(1, original.Revision);
    }

    [Fact]
    public void New_RejectsEmptyIdentityInvalidTimesAndRevisionOverflowOnChange()
    {
        Assert.True(KnowledgeRelationship.New(default, From, To, "links_to",
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, 1, Context.Now, null).IsFailure);
        Assert.True(KnowledgeRelationship.New(new(Guid.NewGuid()), From, To, "links_to",
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, 0, Context.Now, null).IsFailure);
        Assert.True(KnowledgeRelationship.New(new(Guid.NewGuid()), From, To, "links_to",
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, 1, default, null).IsFailure);
        Assert.True(KnowledgeRelationship.New(new(Guid.NewGuid()), From, To, "links_to",
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, 1, Context.Now, Context.Now.AddSeconds(-1)).IsFailure);
        var original = KnowledgeRelationship.New(new(Guid.NewGuid()), From, To, "links_to",
            KnowledgeRelationshipOrigin.MarkdownLink, Evidence, int.MaxValue, Context.Now, null).ToValueOrThrow();
        Assert.True(original.Update(int.MaxValue, To, From, "links_to", original.Origin, Evidence, Context).IsFailure);
        Assert.Empty(original.Update(int.MaxValue, From, To, "links_to", original.Origin, Evidence, Context).ToValueOrThrow().Item2);
    }

    [Fact]
    public void Create_RejectsNullBlankActorDefaultAndNonUtcContext()
    {
        foreach (var context in new[]
                 {
                     null!, new KnowledgeMutationContext(" ", Context.Now),
                     At(default), At(Context.Now.ToOffset(TimeSpan.FromHours(1)))
                 })
            Assert.True(KnowledgeRelationshipOperations.Create(From, To,
                KnowledgeRelationshipOrigin.MarkdownLink, Evidence, context).IsFailure);
    }

    private static KnowledgeMutationContext At(DateTimeOffset now) => new(Context.Actor, now);
}
