using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.Knowledge;

public class KnowledgeDocumentTests
{
    private static readonly KnowledgeMutationContext Context = new(
        "process:knowledge-tests",
        new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void InitialRelationship_RejectsSelfLinkBeforeTheConceptCanBeSaved()
    {
        var (document, _) = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/self-link").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Body",
            Context,
            conceptType: "guidance").ToValueOrThrow();

        Assert.True(document.PrepareInitialRelationships([(document.Id, "supports")]).IsFailure);
        Assert.Equal(1, document.Revision);
    }

    [Fact]
    public void Create_RetainsBodyAndTypedFields()
    {
        var markdown = "# Café 🧭\r\n\r\n" + new string('x', 200_000) + "\n";
        var tags = new[] { "design", "schema" };
        var sources = new[] { new KnowledgeDocumentSource("docs/schema.md", "schema-1", "Schema") };

        var (document, events) = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/unfamiliar").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            markdown,
            Context,
            title: "Typed concept",
            description: "Structured fields",
            conceptType: "future-kind",
            tags: tags,
            sources: sources)
            .ToValueOrThrow();

        Assert.NotEqual(Guid.Empty, document.Id.Value);
        Assert.Equal(markdown, document.Markdown);
        Assert.Equal("Typed concept", document.Title);
        Assert.Equal("Structured fields", document.Description);
        Assert.Equal("future-kind", document.ConceptType);
        Assert.Equal(tags, document.Tags);
        Assert.Equal(sources, document.Sources);
        Assert.Equal(KnowledgeDocumentLifecycle.Stable, document.Lifecycle);
        Assert.Equal(1, document.Revision);
        Assert.Equal(Context.Now, document.CreatedAt);
        Assert.Null(document.UpdatedAt);
        Assert.IsType<KnowledgeDocumentCreated>(Assert.Single(events));
    }

    [Fact]
    public void Create_AllowsIndexesAndLogsWithoutConceptFields()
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
        Assert.Empty(index.Tags);
        Assert.Empty(index.Sources);
        Assert.Null(log.ConceptType);
        Assert.Empty(log.Tags);
        Assert.Empty(log.Sources);
    }

    [Fact]
    public void Create_CopiesTypedListsAndRejectsDuplicateOrEmptyEntries()
    {
        var tags = new List<string> { "design" };
        var sources = new List<KnowledgeDocumentSource>
        {
            new("docs/schema.md", "schema-1", "Schema")
        };
        var document = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/typed-copy").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Body",
            Context,
            title: "Typed copy",
            conceptType: "guidance",
            tags: tags,
            sources: sources).ToValueOrThrow().Item1;

        tags.Add("changed");
        sources.Clear();

        Assert.Equal(["design"], document.Tags);
        Assert.Equal(new KnowledgeDocumentSource("docs/schema.md", "schema-1", "Schema"),
            Assert.Single(document.Sources));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<string>)document.Tags).Add("changed"));
        Assert.True(KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/duplicate-tags").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Body",
            Context,
            conceptType: "guidance",
            tags: ["duplicate", "duplicate"]).IsFailure);
        Assert.True(KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/duplicate-sources").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Body",
            Context,
            conceptType: "guidance",
            sources: [
                new KnowledgeDocumentSource("docs/same.md", null, null),
                new KnowledgeDocumentSource("docs/same.md", "other", null)]).IsFailure);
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
            "Guide",
            "Repository source",
            [],
            [],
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
    public void Update_ReplacesTypedFieldsAndEmitsPreviousAndCurrentSnapshots()
    {
        var (document, _) = KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/typed-update").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Old body",
            Context,
            title: "Old title",
            description: "Old description",
            conceptType: "guidance",
            tags: ["old-tag"],
            sources: [new KnowledgeDocumentSource("docs/old.md", "old", "Old source")]).ToValueOrThrow();
        var changedAt = Context.Now.AddMinutes(1);

        var (updated, events) = document.Update(
            document.Revision,
            "New body",
            "New title",
            "New description",
            ["new-tag"],
            [new KnowledgeDocumentSource("docs/new.md", "new", "New source")],
            "reference",
            KnowledgeDocumentLifecycle.Draft,
            At(changedAt)).ToValueOrThrow();
        var change = Assert.IsType<KnowledgeDocumentUpdated>(Assert.Single(events));

        Assert.Equal(2, updated.Revision);
        Assert.Equal(changedAt, updated.UpdatedAt);
        Assert.Equal("New body", updated.Markdown);
        Assert.Equal("New title", updated.Title);
        Assert.Equal("New description", updated.Description);
        Assert.Equal(["new-tag"], updated.Tags);
        Assert.Equal("docs/new.md", Assert.Single(updated.Sources).Resource);
        Assert.Equal("Old body", change.PreviousMarkdown);
        Assert.Equal("Old title", change.PreviousTitle);
        Assert.Equal("Old description", change.PreviousDescription);
        Assert.Equal(["old-tag"], change.PreviousTags);
        Assert.Equal("docs/old.md", Assert.Single(change.PreviousSources).Resource);
        Assert.Equal("New title", change.Title);
        Assert.Equal("New description", change.Description);
        Assert.Equal("process:knowledge-tests", change.Actor);
        Assert.Equal(changedAt, change.OccurredAtUtc);
    }

    [Fact]
    public void Update_WithInvalidTypeOrLinksPreservesState()
    {
        var document = NewConcept();
        var invalidType = document.Update(
            document.Revision, "Changed", document.Title, document.Description,
            document.Tags, document.Sources, " ", document.Lifecycle, Context);
        var invalidTags = document.Update(
            document.Revision, "Changed", document.Title, document.Description,
            ["duplicate", "duplicate"], document.Sources, document.ConceptType!, document.Lifecycle, Context);
        var invalidSources = document.Update(
            document.Revision, "Changed", document.Title, document.Description,
            document.Tags,
            [new KnowledgeDocumentSource("docs/same.md", null, null),
             new KnowledgeDocumentSource("docs/same.md", null, null)],
            document.ConceptType!, document.Lifecycle, Context);

        Assert.True(invalidType.IsFailure);
        Assert.True(invalidTags.IsFailure);
        Assert.True(invalidSources.IsFailure);
        Assert.Equal("Original body", document.Markdown);
        Assert.Equal(1, document.Revision);
        Assert.Null(document.UpdatedAt);
    }

    [Fact]
    public void Move_ChangesReferenceAndCreatesARevisionEvent()
    {
        var document = NewConcept();
        var movedAt = Context.Now.AddMinutes(1);

        var (moved, events) = KnowledgeDocumentOperations.Move(
            document,
            expectedRevision: 1,
            KnowledgeReference.Concept("concepts/new-name").ToValueOrThrow(),
            At(movedAt)).ToValueOrThrow();

        Assert.Equal(document.Id, moved.Id);
        Assert.Equal("concept:concepts/new-name", moved.Reference.ToString());
        Assert.Equal(2, moved.Revision);
        Assert.Equal(movedAt, moved.UpdatedAt);
        var change = Assert.IsType<KnowledgeDocumentMoved>(Assert.Single(events));
        Assert.Equal("concept:concepts/original", change.PreviousReference.ToString());
        Assert.Equal(moved.Reference, change.Reference);
    }

    [Fact]
    public void Update_WithNoChangesLeavesRevisionTimeAndEventsUnchanged()
    {
        var document = NewConcept();
        var (updated, events) = KnowledgeDocumentOperations.Update(
            document, document.Revision, document.Markdown, At(Context.Now.AddHours(1)))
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

        Assert.IsType<ConcurrencyError>(result.Error);
        Assert.Equal("Original body", document.Markdown);
        Assert.Equal(1, document.Revision);
        Assert.Null(document.UpdatedAt);
    }

    [Fact]
    public void Update_WithInvalidContextOrBackwardsTimePreservesState()
    {
        var document = NewConcept();
        var invalidContexts = new[]
        {
            new KnowledgeMutationContext(" ", Context.Now),
            At(default),
            At(Context.Now.AddMinutes(-1)),
            At(Context.Now.ToOffset(TimeSpan.FromHours(1)))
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
            "Max revision",
            "",
            [],
            [],
            "kind",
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

        Assert.True(New(Guid.Empty, reference, KnowledgeDocumentKind.Concept, 1, Context.Now, null).IsFailure);
        Assert.True(New(Guid.NewGuid(), default, KnowledgeDocumentKind.Concept, 1, Context.Now, null).IsFailure);
        Assert.True(New(Guid.NewGuid(), reference, (KnowledgeDocumentKind)0, 1, Context.Now, null).IsFailure);
        Assert.True(New(Guid.NewGuid(), reference, KnowledgeDocumentKind.Concept, 1, default, null).IsFailure);
        Assert.True(New(Guid.NewGuid(), reference, KnowledgeDocumentKind.Concept, 1, Context.Now,
            Context.Now.AddTicks(-1)).IsFailure);
    }

    [Fact]
    public void CommitStateRejectsInvalidProposedContentAndRevision()
    {
        var document = NewConcept();
        var original = document.CurrentState;
        var validProposal = original with { Revision = original.Revision + 1, UpdatedAt = Context.Now.AddMinutes(1) };

        Assert.IsType<ValidationError>(document.CommitState(validProposal with { Title = " " }).Error);
        Assert.IsType<ValidationError>(document.CommitState(validProposal with { Revision = original.Revision }).Error);
        Assert.IsType<ValidationError>(document.CommitState(validProposal with { UpdatedAt = null }).Error);
        Assert.Equal(original, document.CurrentState);
    }

    private static KnowledgeDocument NewConcept() =>
        KnowledgeDocumentOperations.Create(
            KnowledgeReference.Concept("concepts/original").ToValueOrThrow(),
            KnowledgeDocumentKind.Concept,
            "Original body",
            Context,
            title: "Original",
            conceptType: "custom").ToValueOrThrow().Item1;

    private static Result<KnowledgeDocument> New(
        Guid id,
        KnowledgeReference reference,
        KnowledgeDocumentKind kind,
        int revision,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt) =>
        KnowledgeDocument.New(new KnowledgeDocumentId(id), reference, kind, "Body", "Title", "",
            [], [], "kind", KnowledgeDocumentLifecycle.Stable, revision, createdAt, updatedAt);

    private static KnowledgeMutationContext At(DateTimeOffset now) => new(Context.Actor, now);
}
