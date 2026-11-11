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

    [Fact]
    public void Parse_PreservesTypedYamlAndActualSourceEvidenceLines()
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        const string markdown = "---\ntitle: |\n  Block title\nsources:\n  - id: code\n    resource: '../src/code.cs'\ngenerated: {by: agent, at: '2026-01-01'}\nverified: {valid: true, count: 2}\nlifecycle: draft\n---\n# Body";
        var parsed = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>()
            .Parse(new(Guid.NewGuid(), "knowledge", [new("page.md", markdown), new("index.md", "# Index"),
                new("log.md", "# Log")]), new()).Value!;
        var document = Assert.Single(parsed.Batch.Documents, item => item.Reference == "concept:page");
        using var metadata = JsonDocument.Parse(document.MetadataJson);
        Assert.True(metadata.RootElement.GetProperty("verified").GetProperty("valid").GetBoolean());
        Assert.Equal(2, metadata.RootElement.GetProperty("verified").GetProperty("count").GetInt32());
        Assert.Equal("agent", metadata.RootElement.GetProperty("generated").GetProperty("by").GetString());
        Assert.Equal("Draft", document.Lifecycle);
        Assert.Equal("Block title\n", document.Title);
        Assert.Contains(parsed.Batch.Documents, item => item.Reference == "concept:index" && item.Kind == "Index");
        Assert.Contains(parsed.Batch.Documents, item => item.Reference == "concept:log" && item.Kind == "Log");
        var source = Assert.Single(parsed.Batch.Edges, item => item.Relation == "derived_from");
        Assert.Equal("source:src/code.cs", source.ToReference);
        Assert.Equal("6", source.Location);
        Assert.Equal("../src/code.cs", source.OriginalTarget);
    }

    [Fact]
    public void Parse_ProjectsMarkdownLinksNotCodeAndKeepsEvidenceAndOriginalTargets()
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        const string markdown = "# Body\n[Reference][target]\n[Nested](other(2).md)\n[Root](/other.md)\n`[Code](fake.md)`\n```\n[Code](fake.md)\n```\n\n[target]: other.md#section\n";
        var result = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>()
            .Parse(new(Guid.NewGuid(), "knowledge", [new("page.md", markdown)]), new());
        Assert.True(result.IsSuccess, result.Error?.ToString());
        var edges = result.Value!.Batch.Edges;
        Assert.Equal(3, edges.Length);
        Assert.Contains(edges, edge => edge.ToReference == "concept:other" && edge.Anchor == "section"
            && edge.Location == "2" && edge.OriginalTarget == "other.md#section");
        Assert.Contains(edges, edge => edge.ToReference == "concept:other(2)" && edge.Location == "3");
        Assert.Contains(edges, edge => edge.ToReference == "concept:other" && edge.OriginalTarget == "/other.md");
    }

    [Theory]
    [InlineData("[Escape](../../outside.md)")]
    [InlineData("[Escape](%2e%2e/%2e%2e/outside.md)")]
    [InlineData("[Absolute](file:///etc/passwd)")]
    [InlineData("[Absolute](C:/outside.md)")]
    [InlineData("[Unsafe](folder\\outside.md)")]
    [InlineData("---\nresource: ../../outside.md\n---\n# Body")]
    [InlineData("---\ntype: ''\n---\n# Body")]
    public void Parse_RejectsUnsafeReferencesAndInvalidDomainValues(string content)
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        var result = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>()
            .Parse(new(Guid.NewGuid(), "knowledge", [new("page.md", content)]), new());
        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Parse_AcceptsDefaultContentCountAndPathBoundariesAndRejectsAboveThem()
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>();
        var options = new KnowledgeImportOptions();
        Assert.Equal(16 * 1024 * 1024, options.MaxRequestBytes);
        Assert.Equal(10 * 1024 * 1024, options.MaxContentBytes);
        Assert.Equal(1024 * 1024, options.MaxDocumentBytes);
        Assert.Equal(1000, options.MaxDocuments);
        Assert.Equal(512, options.MaxPathBytes);
        Assert.Equal(50 * 1024 * 1024, options.MaxPendingBytes);
        Assert.Equal(TimeSpan.FromHours(24), options.PreviewLifetime);
        var content = new string('a', options.MaxDocumentBytes);
        var maximum = Enumerable.Range(0, 10).Select(index => new KnowledgeBundleDocument($"{index}.md", content)).ToArray();
        Assert.True(reader.Parse(new(Guid.NewGuid(), "knowledge", maximum), options).IsSuccess);
        Assert.True(reader.Parse(new(Guid.NewGuid(), "knowledge", [..maximum, new("extra.md", "a")]), options).IsFailure);
        Assert.True(reader.Parse(new(Guid.NewGuid(), "knowledge", [new("big.md", content + "a")]), options).IsFailure);
        var count = Enumerable.Range(0, 1000).Select(index => new KnowledgeBundleDocument($"{index}.md", "")).ToArray();
        Assert.True(reader.Parse(new(Guid.NewGuid(), "knowledge", count), options).IsSuccess);
        Assert.True(reader.Parse(new(Guid.NewGuid(), "knowledge", [..count, new("extra.md", "")]), options).IsFailure);
        var path = new string('é', 254) + "a.md";
        Assert.True(reader.Parse(new(Guid.NewGuid(), "knowledge", [new(path, "")]), options).IsSuccess);
        Assert.True(reader.Parse(new(Guid.NewGuid(), "knowledge", [new("a" + path, "")]), options).IsFailure);
    }

    [Theory]
    [InlineData("---\nvalue: &self {again: *self}\n---\n# Body")]
    [InlineData("---\nlifecycle: [draft]\n---\n# Body")]
    [InlineData("---\ntype: {nested: value}\n---\n# Body")]
    [InlineData("[Escaped](folder/%2e%2e/%2e%2e/%2e%2e/file.md)")]
    public void Parse_RejectsInvalidOrUnboundedMetadataAndReferences(string content)
    {
        using var provider = new ServiceCollection().AddSqlitePersistence("unused.sqlite").BuildServiceProvider();
        using var scope = provider.CreateScope();
        var result = scope.ServiceProvider.GetRequiredService<IKnowledgeBundleReader>()
            .Parse(new(Guid.NewGuid(), "knowledge", [new("page.md", content)]), new());
        Assert.True(result.IsFailure);
    }
}
