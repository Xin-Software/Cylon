using System.Text.Json;
using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Knowledge;

public class KnowledgeDocumentTests
{
    private static readonly KnowledgeMutationContext Context = new(
        "process:knowledge-tests",
        new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Create_RetainsExactLongMarkdownAndCreatesStableConcept()
    {
        var markdown = "# Café 🧭\r\n\r\n" + new string('x', 200_000) + "\n";

        var (document, events) = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/unfamiliar").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            markdown,
            Context,
            conceptType: "future-kind")
            .ToValueOrThrow();

        Assert.NotEqual(Guid.Empty, document.Id.Value);
        Assert.Equal(markdown, document.Markdown);
        Assert.Equal("future-kind", document.ConceptType);
        Assert.Equal(KnowledgeDocumentLifecycle.Stable, document.Lifecycle);
        Assert.Equal(1, document.Revision);
        Assert.Equal(Context.Now, document.CreatedAt);
        Assert.Null(document.UpdatedAt);
        Assert.IsType<KnowledgeDocumentCreated>(Assert.Single(events));
    }

    [Fact]
    public void Create_AllowsIndexesAndLogsWithoutConceptTypeOrMetadata()
    {
        var index = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Index("index").ToValueOrThrow(),
            KnowledgeDocumentKind.Index,
            string.Empty,
            Context).ToValueOrThrow().Item1;
        var log = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Log("log").ToValueOrThrow(),
            KnowledgeDocumentKind.Log,
            "Update log",
            Context).ToValueOrThrow().Item1;

        Assert.Null(index.ConceptType);
        Assert.Empty(index.Metadata);
        Assert.Null(log.ConceptType);
        Assert.Empty(log.Metadata);
    }

    [Fact]
    public void Create_CopiesMetadataAndJsonValuesDefensively()
    {
        using var source = JsonDocument.Parse("""{"nested":{"value":"original"}}""");
        var nested = source.RootElement.Clone();
        var metadata = new Dictionary<string, JsonElement> { ["future"] = nested };
        var result = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/metadata").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Body",
            Context,
            conceptType: "new-type",
            metadata: metadata);
        var document = result.ToValueOrThrow().Item1;

        metadata.Clear();
        source.Dispose();

        Assert.Equal("""{"nested":{"value":"original"}}""",
            document.Metadata["future"].GetRawText());
        Assert.Throws<NotSupportedException>(() =>
            ((IDictionary<string, JsonElement>)document.Metadata).Add("changed", default));
    }

    [Fact]
    public void Create_RejectsConceptsWithoutTypeAndRejectsMismatchedOrSourceKinds()
    {
        var reference = KnowledgeReference.Concept("concepts/type").ToValueOrThrow();
        var source = KnowledgeReference.RepositorySource("docs/guide.md").ToValueOrThrow();

        Assert.True(KnowledgeDocumentOperations.Create(
            reference, KnowledgeDocumentKind.Concept, "Body", Context).IsFailure);
        Assert.True(KnowledgeDocumentOperations.Create(
            KnowledgeReference.Index("concepts/index").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Body",
            Context,
            conceptType: "valid").IsFailure);
        Assert.True(KnowledgeDocumentOperations.Create(
            source, KnowledgeDocumentKind.Source, "Source", Context).IsFailure);
    }

    [Fact]
    public void New_RehydratesSourceWithoutMutationEvents()
    {
        var document = KnowledgeDocument.New(
            new KnowledgeDocumentId(Guid.NewGuid()),
            KnowledgeReference.RepositorySource("docs/guide.md").ToValueOrThrow(),
            KnowledgeDocumentKind.Source,
            "Read-only source projection",
            metadata: null,
            conceptType: null,
            KnowledgeDocumentLifecycle.Stable,
            revision: 3,
            createdAt: Context.Now,
            updatedAt: null).ToValueOrThrow();

        Assert.Equal(3, document.Revision);
        Assert.True(KnowledgeDocumentOperations.Update(
            document, document.Revision, "Changed", Context).IsFailure);
        Assert.Equal("Read-only source projection", document.Markdown);
    }

    [Fact]
    public void UpdateContent_PreservesUnknownMetadataAndRemovesCurrentVerification()
    {
        var metadata = Metadata(
            ("x-future", """{"keep":[1,"two"]}"""),
            ("verified", """{"by":"process:old-check","at":"2026-11-07T12:00:00Z"}"""));
        var (document, _) = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/evidence").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Old verified content",
            Context,
            conceptType: "unknown-concept",
            metadata: metadata).ToValueOrThrow();
        var changedAt = Context.Now.AddMinutes(1);

        var (updated, events) = KnowledgeDocumentOperations.Update(
            document, document.Revision, "New content", Context with { Now = changedAt })
            .ToValueOrThrow();
        var change = Assert.IsType<KnowledgeDocumentUpdated>(Assert.Single(events));

        Assert.Equal(2, updated.Revision);
        Assert.Equal(changedAt, updated.UpdatedAt);
        Assert.Equal("""{"keep":[1,"two"]}""", updated.Metadata["x-future"].GetRawText());
        Assert.False(updated.Metadata.ContainsKey("verified"));
        Assert.Equal("Old verified content", change.PreviousMarkdown);
        Assert.Equal(metadata["verified"].GetRawText(), change.PreviousMetadata["verified"].GetRawText());
        Assert.Equal("New content", change.Markdown);
        Assert.Equal("process:knowledge-tests", change.Actor);
        Assert.Equal(changedAt, change.OccurredAtUtc);
    }

    [Fact]
    public void UpdateContent_RemovesVerificationFromImportedFrontmatterMetadata()
    {
        var metadata = new Dictionary<string, JsonElement>
        {
            ["rawFrontmatter"] = JsonSerializer.SerializeToElement(
                "title: Example\nverified: { by: reviewer }\nx-future: keep")
        };
        var (document, _) = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/frontmatter").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Original",
            Context,
            conceptType: "type",
            metadata: metadata).ToValueOrThrow();

        var (_, events) = document.Update(1, "Changed", Context with { Now = Context.Now.AddMinutes(1) })
            .ToValueOrThrow();

        var change = Assert.IsType<KnowledgeDocumentUpdated>(Assert.Single(events));
        var frontmatter = change.Metadata["rawFrontmatter"].GetString();
        Assert.DoesNotContain("verified:", frontmatter, StringComparison.Ordinal);
        Assert.Contains("x-future: keep", frontmatter);
    }

    [Fact]
    public void Move_ChangesReferenceAndCreatesARevisionEvent()
    {
        var (document, _) = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/old-name").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Body",
            Context,
            conceptType: "type").ToValueOrThrow();
        var movedAt = Context.Now.AddMinutes(1);

        var (moved, events) = KnowledgeDocumentOperations.Move(
            document,
            expectedRevision: 1,
            KnowledgeReference.Concept("concepts/new-name").ToValueOrThrow(),
            Context with { Now = movedAt }).ToValueOrThrow();

        Assert.Equal(document.Id, moved.Id);
        Assert.Equal("concept:concepts/new-name", moved.Reference.ToString());
        Assert.Equal(2, moved.Revision);
        Assert.Equal(movedAt, moved.UpdatedAt);
        var change = Assert.IsType<KnowledgeDocumentMoved>(Assert.Single(events));
        Assert.Equal("concept:concepts/old-name", change.PreviousReference.ToString());
        Assert.Equal(moved.Reference, change.Reference);
    }

    [Fact]
    public void Update_WithChangedMetadataAndUnchangedContentPreservesVerification()
    {
        var originalMetadata = Metadata(("verified", """{"by":"process:check"}"""));
        var (document, _) = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/meta-update").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Body",
            Context,
            conceptType: "kind",
            metadata: originalMetadata).ToValueOrThrow();

        var updatedMetadata = Metadata(
            ("verified", """{"by":"process:check"}"""),
            ("custom", "\"value\""));
        var (updated, events) = KnowledgeDocumentOperations.Update(
            document,
            document.Revision,
            document.Markdown,
            updatedMetadata,
            document.ConceptType,
            document.Lifecycle,
            Context with { Now = Context.Now.AddMinutes(1) }).ToValueOrThrow();

        Assert.Equal("value", updated.Metadata["custom"].GetString());
        Assert.True(updated.Metadata.ContainsKey("verified"));
        Assert.Single(events);
    }

    [Fact]
    public void Update_WithInvalidTypeOrMetadataPreservesState()
    {
        var document = NewConcept();
        var invalidMetadata = new Dictionary<string, JsonElement> { ["invalid"] = default };

        var invalidType = KnowledgeDocumentOperations.Update(
            document,
            document.Revision,
            "Changed",
            document.Metadata,
            " ",
            document.Lifecycle,
            Context);
        var invalidMetadataResult = KnowledgeDocumentOperations.Update(
            document,
            document.Revision,
            "Changed",
            invalidMetadata,
            document.ConceptType,
            document.Lifecycle,
            Context);

        Assert.True(invalidType.IsFailure);
        Assert.True(invalidMetadataResult.IsFailure);
        Assert.Equal("Original body", document.Markdown);
        Assert.Equal(1, document.Revision);
        Assert.Null(document.UpdatedAt);
    }

    [Fact]
    public void Update_LifecycleChangeIncrementsRevision()
    {
        var document = NewConcept();

        var (updated, events) = KnowledgeDocumentOperations.Update(
            document,
            document.Revision,
            document.Markdown,
            document.Metadata,
            document.ConceptType,
            KnowledgeDocumentLifecycle.Draft,
            Context).ToValueOrThrow();

        Assert.Equal(KnowledgeDocumentLifecycle.Draft, updated.Lifecycle);
        Assert.Equal(2, updated.Revision);
        Assert.IsType<KnowledgeDocumentUpdated>(Assert.Single(events));
    }

    [Fact]
    public void Update_EventMetadataIsImmutable()
    {
        var document = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/event-copy").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Original",
            Context,
            conceptType: "kind",
            metadata: Metadata(("x-future", "\"original\""))).ToValueOrThrow().Item1;
        var change = Assert.IsType<KnowledgeDocumentUpdated>(Assert.Single(
            KnowledgeDocumentOperations.Update(
                document, document.Revision, "Changed", Context with { Now = Context.Now.AddMinutes(1) })
                .ToValueOrThrow().Item2));

        Assert.Throws<NotSupportedException>(() =>
            ((IDictionary<string, JsonElement>)change.PreviousMetadata).Add("changed", default));
        Assert.Equal("original", change.PreviousMetadata["x-future"].GetString());
    }

    [Fact]
    public void Update_WithNoChangesLeavesRevisionTimeAndEventsUnchanged()
    {
        var document = NewConcept();
        var (updated, events) = KnowledgeDocumentOperations.Update(
            document, document.Revision, document.Markdown, Context with { Now = Context.Now.AddHours(1) })
            .ToValueOrThrow();

        Assert.Same(document, updated);
        Assert.Empty(events);
        Assert.Equal(1, updated.Revision);
        Assert.Null(updated.UpdatedAt);
    }

    [Fact]
    public void Update_WithRevisionConflictPreservesState()
    {
        var document = NewConcept();

        var result = KnowledgeDocumentOperations.Update(document, 0, "Changed", Context);

        Assert.True(result.IsFailure);
        Assert.Equal("Original body", document.Markdown);
        Assert.Equal(1, document.Revision);
        Assert.Null(document.UpdatedAt);
    }

    [Fact]
    public void UpdateAndMove_WithStaleRevisionReportConflictBeforeTimestampValidation()
    {
        var document = NewConcept();
        KnowledgeDocumentOperations.Update(
            document, 1, "Changed", Context with { Now = Context.Now.AddMinutes(2) }).ToValueOrThrow();

        var update = KnowledgeDocumentOperations.Update(document, 1, "Stale", Context);
        var move = KnowledgeDocumentOperations.Move(
            document,
            1,
            KnowledgeReference.Concept("concepts/stale-move").ToValueOrThrow(),
            Context);

        Assert.IsType<ConcurrencyError>(update.Error);
        Assert.IsType<ConcurrencyError>(move.Error);
    }

    [Fact]
    public void Update_WithInvalidContextOrBackwardsTimePreservesState()
    {
        var document = NewConcept();
        var invalidContexts = new[]
        {
            Context with { Actor = " " },
            Context with { Now = default },
            Context with { Now = Context.Now.AddMinutes(-1) },
            Context with { Now = Context.Now.ToOffset(TimeSpan.FromHours(1)) }
        };

        foreach (var context in invalidContexts)
        {
            var result = KnowledgeDocumentOperations.Update(document, 1, "Changed", context);

            Assert.True(result.IsFailure);
            Assert.Equal("Original body", document.Markdown);
            Assert.Equal(1, document.Revision);
            Assert.Null(document.UpdatedAt);
        }
    }

    [Fact]
    public void Update_WithRevisionOverflowPreservesState()
    {
        var document = KnowledgeDocument.New(
            new KnowledgeDocumentId(Guid.NewGuid()),
            KnowledgeReference.Concept("concepts/max-revision").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Original body",
            metadata: null,
            conceptType: "kind",
            KnowledgeDocumentLifecycle.Stable,
            revision: int.MaxValue,
            createdAt: Context.Now,
            updatedAt: null).ToValueOrThrow();

        var result = KnowledgeDocumentOperations.Update(document, int.MaxValue, "Changed", Context);

        Assert.True(result.IsFailure);
        Assert.Equal("Original body", document.Markdown);
        Assert.Equal(int.MaxValue, document.Revision);
        Assert.Null(document.UpdatedAt);
    }

    [Fact]
    public void New_RejectsEmptyIdentityInvalidKindLifecycleAndTimestamps()
    {
        var reference = KnowledgeReference.Concept("concepts/invalid").ToValueOrThrow();

        Assert.True(KnowledgeDocument.New(
            new KnowledgeDocumentId(Guid.Empty), reference, KnowledgeDocumentKind.Concept, "Body",
            null, "kind", KnowledgeDocumentLifecycle.Stable, 1, Context.Now, null).IsFailure);
        Assert.True(KnowledgeDocument.New(
            new KnowledgeDocumentId(Guid.NewGuid()), default, KnowledgeDocumentKind.Concept, "Body",
            null, "kind", KnowledgeDocumentLifecycle.Stable, 1, Context.Now, null).IsFailure);
        Assert.True(KnowledgeDocument.New(
            new KnowledgeDocumentId(Guid.NewGuid()), reference, (KnowledgeDocumentKind)0, "Body",
            null, "kind", KnowledgeDocumentLifecycle.Stable, 1, Context.Now, null).IsFailure);
        Assert.True(KnowledgeDocument.New(
            new KnowledgeDocumentId(Guid.NewGuid()), reference, KnowledgeDocumentKind.Concept, "Body",
            null, "kind", (KnowledgeDocumentLifecycle)0, 1, Context.Now, null).IsFailure);
        Assert.True(KnowledgeDocument.New(
            new KnowledgeDocumentId(Guid.NewGuid()), reference, KnowledgeDocumentKind.Concept, "Body",
            null, "kind", KnowledgeDocumentLifecycle.Stable, 1, Context.Now, Context.Now.AddTicks(-1)).IsFailure);
    }

    private static KnowledgeDocument NewConcept() =>
        KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/original").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Original body",
            Context,
            conceptType: "custom").ToValueOrThrow().Item1;

    private static IReadOnlyDictionary<string, JsonElement> Metadata(
        params (string Key, string Json)[] entries)
    {
        var result = new Dictionary<string, JsonElement>();

        foreach (var (key, json) in entries)
        {
            using var document = JsonDocument.Parse(json);
            result.Add(key, document.RootElement.Clone());
        }

        return result;
    }
}
