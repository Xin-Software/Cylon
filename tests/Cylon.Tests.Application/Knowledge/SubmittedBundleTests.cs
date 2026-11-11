using System.Text.Json;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Cylon.Tests.Application.Knowledge;

public sealed class SubmittedBundleTests
{
    [Fact]
    public void Parse_PreservesExactMarkdownMetadataAndRelativeEvidence()
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>();
        const string markdown = "---\r\ntype: Guideline\r\ntitle: 'Exact title'\r\ntags: [one, two]\r\ncustom: {nested: value}\r\nsources:\r\n  - resource: ../../src/code.cs\r\n---\r\n# Title\r\n[Next](../target.md#section)\r\n[Self](#title)\r\n";

        var result = reader.Parse(new(Guid.NewGuid(), "bundles/knowledge/",
            [new("folder/page.md", markdown), new("target.md", "# Target")]), new());

        Assert.True(result.IsSuccess, result.Error?.ToString());
        var parsed = result.Value!;
        Assert.Equal("bundles/knowledge", parsed.BundleRoot);
        var document = Assert.Single(parsed.Batch.Documents, item => item.Reference == "concept:folder/page");
        Assert.Equal(markdown, document.Markdown);
        Assert.Equal("Exact title", document.Title);
        using var metadata = JsonDocument.Parse(document.MetadataJson);
        Assert.Equal("value", metadata.RootElement.GetProperty("custom").GetProperty("nested").GetString());
        Assert.Equal(2, metadata.RootElement.GetProperty("tags").GetArrayLength());
        Assert.Contains(parsed.Batch.Edges, edge => edge.ToReference == "concept:target"
            && edge.Anchor == "section" && edge.Location == "10"
            && edge.OriginalTarget == "../target.md#section" && edge.Relation == "links_to");
        Assert.Contains(parsed.Batch.Edges, edge => edge.ToReference == "concept:folder/page" && edge.Anchor == "title");
        Assert.Contains(parsed.Batch.Edges, edge => edge.ToReference == "source:bundles/src/code.cs"
            && edge.Relation == "derived_from");
        Assert.DoesNotContain(parsed.Batch.Documents, item => item.Owner == "source");
    }

    [Theory]
    [InlineData("../bad.md", "# text")]
    [InlineData("/bad.md", "# text")]
    [InlineData("C:/bad.md", "# text")]
    [InlineData("a\\bad.md", "# text")]
    [InlineData("a//bad.md", "# text")]
    [InlineData("a/./bad.md", "# text")]
    [InlineData("bad.txt", "# text")]
    [InlineData("bad.md", "---\ntags: [unclosed\n---\n# text")]
    [InlineData("bad.md", "---\ntitle: one\ntitle: two\n---\n# text")]
    [InlineData("bad.md", "---\n- sequence\n---\n# text")]
    public void Parse_RejectsInvalidPathsAndYaml(string path, string content)
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        var result = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>()
            .Parse(new(Guid.NewGuid(), "knowledge", [new(path, content)]), new());
        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Parse_ValidatesUtf8DuplicatesAndConfiguredBoundaries()
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>();
        KnowledgeBundleSubmission Request(params KnowledgeBundleDocument[] documents) =>
            new(Guid.NewGuid(), "knowledge", documents);
        Assert.True(reader.Parse(Request(new KnowledgeBundleDocument("bad.md", "\ud800")), new()).IsFailure);
        Assert.True(reader.Parse(Request(new("same.md", "a"), new("same.MD", "b")), new()).IsFailure);
        Assert.True(reader.Parse(Request(new KnowledgeBundleDocument("a.md", "éé")), new() { MaxDocumentBytes = 3 }).IsFailure);
        Assert.True(reader.Parse(Request(new KnowledgeBundleDocument("a.md", "éé")), new() { MaxDocumentBytes = 4 }).IsSuccess);
        Assert.True(reader.Parse(Request(new("a.md", "aa"), new("b.md", "bb")),
            new() { MaxContentBytes = 3 }).IsFailure);
        Assert.True(reader.Parse(Request(new("a.md", "a"), new("b.md", "b")),
            new() { MaxDocuments = 1 }).IsFailure);
        Assert.True(reader.Parse(Request(new KnowledgeBundleDocument("é.md", "a")), new() { MaxPathBytes = 4 }).IsFailure);
    }

    [Fact]
    public void Fingerprint_IsOrderIndependentButPreservesExactContentAndRoot()
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>();
        var id = Guid.NewGuid();
        var first = reader.Parse(new(id, "knowledge/", [new("a.md", "a\n"), new("b.md", "b")]), new()).Value!;
        var reordered = reader.Parse(new(id, "knowledge", [new("b.md", "b"), new("a.md", "a\n")]), new()).Value!;
        var changed = reader.Parse(new(id, "knowledge", [new("a.md", "a\r\n"), new("b.md", "b")]), new()).Value!;
        var root = reader.Parse(new(id, "other", [new("a.md", "a\n"), new("b.md", "b")]), new()).Value!;
        Assert.Equal(first.Fingerprint, reordered.Fingerprint);
        Assert.NotEqual(first.Fingerprint, changed.Fingerprint);
        Assert.NotEqual(first.Fingerprint, root.Fingerprint);
        Assert.StartsWith("v1:", first.Fingerprint);
    }
}
