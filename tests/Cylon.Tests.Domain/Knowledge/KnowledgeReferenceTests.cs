using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Knowledge;

public class KnowledgeReferenceTests
{
    [Fact]
    public void Concept_PreservesNamespacedPathWithoutNormalizing()
    {
        const string path = "domain/café concept";

        var reference = KnowledgeReference.Concept(path).ToValueOrThrow();

        Assert.Equal(KnowledgeReferenceKind.Concept, reference.Kind);
        Assert.Equal(path, reference.Value);
        Assert.Equal($"concept:{path}", reference.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/domain/concept")]
    [InlineData("../concept")]
    [InlineData("domain/../concept")]
    [InlineData("domain//concept")]
    [InlineData("domain/concept.md")]
    public void Concept_RejectsInvalidOrReservedPaths(string path)
    {
        var result = KnowledgeReference.Concept(path);

        Assert.True(result.IsFailure);
    }

    [Theory]
    [InlineData("index")]
    [InlineData("domain/index")]
    [InlineData("log")]
    [InlineData("domain/log")]
    public void Concept_RejectsReservedDocumentNames(string path)
    {
        Assert.True(KnowledgeReference.Concept(path).IsFailure);
    }

    [Fact]
    public void IndexAndLog_AcceptOnlyTheirReservedNames()
    {
        Assert.True(KnowledgeReference.Index("domain/index").IsSuccess);
        Assert.True(KnowledgeReference.Log("domain/log").IsSuccess);
        Assert.True(KnowledgeReference.Index("domain/concept").IsFailure);
        Assert.True(KnowledgeReference.Log("domain/concept").IsFailure);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/src/file.cs")]
    [InlineData("C:foo")]
    [InlineData("C:/foo")]
    [InlineData(@"C:\foo")]
    [InlineData(@"\\server\share\file.cs")]
    [InlineData("//server/share/file.cs")]
    [InlineData(@"\rooted\file.cs")]
    [InlineData("../src/file.cs")]
    [InlineData("src/../file.cs")]
    [InlineData("src//file.cs")]
    public void RepositorySource_RejectsInvalidRepositoryPaths(string path)
    {
        Assert.True(KnowledgeReference.RepositorySource(path).IsFailure);
    }

    [Fact]
    public void RepositorySource_PreservesOriginalPath()
    {
        const string path = "src/Cylon.Domain/Knowledge/KnowledgeDocument.cs";

        var reference = KnowledgeReference.RepositorySource(path).ToValueOrThrow();

        Assert.Equal(path, reference.Value);
        Assert.Equal($"source:{path}", reference.ToString());
    }

    [Theory]
    [InlineData("relative/resource")]
    [InlineData("")]
    public void External_RejectsNonAbsoluteResources(string resource)
    {
        Assert.True(KnowledgeReference.External(resource).IsFailure);
    }

    [Fact]
    public void External_PreservesOriginalIdentityWithoutCollapsingResources()
    {
        const string original = "HTTPS://example.test:443/a/../b";

        var reference = KnowledgeReference.External(original).ToValueOrThrow();
        var other = KnowledgeReference.External("https://example.test/b").ToValueOrThrow();

        Assert.Equal(original, reference.Value);
        Assert.Equal($"external:{original}", reference.ToString());
        Assert.NotEqual(reference, other);
    }
}
