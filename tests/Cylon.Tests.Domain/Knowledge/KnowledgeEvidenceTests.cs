using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Knowledge;

public class KnowledgeEvidenceTests
{
    private static readonly KnowledgeReference Document =
        KnowledgeReference.RepositorySource("docs/design.md").ToValueOrThrow();

    [Fact]
    public void New_RetainsExactAnchorContextAndOriginalTarget()
    {
        var evidence = KnowledgeEvidence.New(
            Document, 3, "  The link explains Café 🧭.\r\n", anchor: "#Café",
            originalTarget: "../未解決.md#Case%20Sensitive").ToValueOrThrow();

        Assert.Equal(Document, evidence.Document);
        Assert.Equal(3, evidence.Revision);
        Assert.Equal("#Café", evidence.Anchor);
        Assert.Equal("  The link explains Café 🧭.\r\n", evidence.Context);
        Assert.Equal("../未解決.md#Case%20Sensitive", evidence.OriginalTarget);
    }

    [Fact]
    public void New_AllowsLineLocationWithoutAnchorAndDoesNotExposeMutableProperties()
    {
        var location = KnowledgeTextLocation.New(2, 7).ToValueOrThrow();
        var evidence = KnowledgeEvidence.New(Document, 1, "A statement", location: location).ToValueOrThrow();

        Assert.Equal(location, evidence.Location);
        Assert.Null(evidence.Anchor);
        Assert.Null(evidence.OriginalTarget);
        Assert.All(typeof(KnowledgeEvidence).GetProperties(), property => Assert.Null(property.SetMethod));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public void New_RejectsMissingContext(string? context)
    {
        Assert.True(KnowledgeEvidence.New(Document, 1, context!, anchor: "section").IsFailure);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void New_RejectsNonpositiveDocumentRevision(int revision)
    {
        Assert.True(KnowledgeEvidence.New(Document, revision, "Context", anchor: "section").IsFailure);
    }

    [Fact]
    public void New_RejectsInvalidOrExternalSupportingDocumentsAndMissingLocations()
    {
        Assert.True(KnowledgeEvidence.New(default, 1, "Context", anchor: "section").IsFailure);
        Assert.True(KnowledgeEvidence.New(
            KnowledgeReference.External("https://example.test/evidence").ToValueOrThrow(),
            1, "Context", anchor: "section").IsFailure);
        Assert.True(KnowledgeEvidence.New(Document, 1, "Context").IsFailure);
        Assert.True(KnowledgeEvidence.New(Document, 1, "Context", anchor: " ").IsFailure);
        Assert.True(KnowledgeEvidence.New(Document, 1, "Context", location: default(KnowledgeTextLocation)).IsFailure);
        Assert.True(KnowledgeEvidence.New(
            Document, 1, "Context", anchor: " ", location: KnowledgeTextLocation.New(1, 1).ToValueOrThrow()).IsFailure);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(2, 1)]
    public void TextLocation_RejectsInvalidInclusiveLineRange(int firstLine, int lastLine)
    {
        Assert.True(KnowledgeTextLocation.New(firstLine, lastLine).IsFailure);
    }

    [Fact]
    public void New_AllowsBothLocationsAndPreservesEmptyOriginalTarget()
    {
        var evidence = KnowledgeEvidence.New(
            Document, 1, "Context", anchor: "label",
            location: KnowledgeTextLocation.New(1, 1).ToValueOrThrow(),
            originalTarget: "").ToValueOrThrow();

        Assert.Equal("label", evidence.Anchor);
        Assert.Equal(1, evidence.Location!.Value.FirstLine);
        Assert.Equal("", evidence.OriginalTarget);
    }
}
