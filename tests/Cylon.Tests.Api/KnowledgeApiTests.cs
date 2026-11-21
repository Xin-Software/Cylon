using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cylon.Application;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Domain.Knowledge;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;

namespace Cylon.Tests.Api;

public sealed class KnowledgeApiTests
{
    [Fact]
    public async Task ConceptCreate_WithExplicitRelationships_ReturnsTheEdgeAtRevisionOne()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var targetCreate = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/explicit-target","markdown":"# Target","title":"Target","description":"","type":"guidance"}"""));
        Assert.Equal(HttpStatusCode.Created, targetCreate.StatusCode);
        using var targetJson = await JsonDocument.ParseAsync(await targetCreate.Content.ReadAsStreamAsync());
        var targetId = targetJson.RootElement.GetProperty("id").GetGuid();

        using var sourceCreate = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            $$"""{"reference":"concept:api/explicit-source","markdown":"# Source","title":"Source","description":"","type":"guidance","relationships":[{"targetId":"{{targetId:D}}","relation":"supports"}]}"""));

        Assert.Equal(HttpStatusCode.Created, sourceCreate.StatusCode);
        Assert.Equal("\"1\"", sourceCreate.Headers.ETag?.Tag);
        using var query = AgentPost(
            "/api/knowledge/relationships/query",
            """{"reference":"concept:api/explicit-source","direction":"outgoing"}""");
        using var relationships = await client.SendAsync(query);
        Assert.Equal(HttpStatusCode.OK, relationships.StatusCode);
        using var result = await JsonDocument.ParseAsync(await relationships.Content.ReadAsStreamAsync());
        var edge = Assert.Single(result.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("concept:api/explicit-source", edge.GetProperty("fromReference").GetString());
        Assert.Equal("concept:api/explicit-target", edge.GetProperty("toReference").GetString());
        Assert.Equal("supports", edge.GetProperty("relation").GetString());
        Assert.Equal("AuthoredAssertion", edge.GetProperty("origin").GetString());
        Assert.Equal(1, edge.GetProperty("evidenceRevision").GetInt32());

        using var pathQuery = AgentPost(
            "/api/knowledge/relationships/path",
            """{"fromReference":"concept:api/explicit-source","toReference":"concept:api/explicit-target","relation":"supports"}""");
        using var path = await client.SendAsync(pathQuery);
        Assert.Equal(HttpStatusCode.OK, path.StatusCode);
        using var pathResult = await JsonDocument.ParseAsync(await path.Content.ReadAsStreamAsync());
        Assert.Equal(
            ["concept:api/explicit-source", "concept:api/explicit-target"],
            pathResult.RootElement.GetProperty("references").EnumerateArray().Select(reference => reference.GetString()));

        using var historyQuery = AgentPost(
            "/api/knowledge/relationships/history",
            """{"reference":"concept:api/explicit-source","direction":"outgoing"}""");
        using var history = await client.SendAsync(historyQuery);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
    }

    [Fact]
    public async Task ConceptCreate_WithUnknownRelationshipTarget_RejectsAllWrites()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var targetCreate = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/known-target","markdown":"# Target","title":"Target","description":"","type":"guidance"}"""));
        Assert.Equal(HttpStatusCode.Created, targetCreate.StatusCode);
        using var targetJson = await JsonDocument.ParseAsync(await targetCreate.Content.ReadAsStreamAsync());
        var targetId = targetJson.RootElement.GetProperty("id").GetGuid();

        using var sourceCreate = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            $$"""{"reference":"concept:api/unknown-target-source","markdown":"# Source","title":"Source","description":"","type":"guidance","relationships":[{"targetId":"{{targetId:D}}","relation":"supports"},{"targetId":"00000000-0000-0000-0000-000000000001","relation":"supports"}]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, sourceCreate.StatusCode);
        using var missing = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Funknown-target-source");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var query = AgentPost(
            "/api/knowledge/relationships/query",
            """{"reference":"concept:api/known-target","direction":"incoming"}""");
        using var relationships = await client.SendAsync(query);
        Assert.Equal(HttpStatusCode.OK, relationships.StatusCode);
        using var result = await JsonDocument.ParseAsync(await relationships.Content.ReadAsStreamAsync());
        Assert.Empty(result.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ConceptCreate_WithDuplicateRelationshipPair_RejectsWholeCreate()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var targetCreate = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/duplicate-target","markdown":"# Target","title":"Target","description":"","type":"guidance"}"""));
        Assert.Equal(HttpStatusCode.Created, targetCreate.StatusCode);
        using var targetJson = await JsonDocument.ParseAsync(await targetCreate.Content.ReadAsStreamAsync());
        var targetId = targetJson.RootElement.GetProperty("id").GetGuid();

        using var sourceCreate = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            $$"""{"reference":"concept:api/duplicate-source","markdown":"# Source","title":"Source","description":"","type":"guidance","relationships":[{"targetId":"{{targetId:D}}","relation":"supports"},{"targetId":"{{targetId:D}}","relation":"supports"}]}"""));

        Assert.Equal(HttpStatusCode.BadRequest, sourceCreate.StatusCode);
        using var missing = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fduplicate-source");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task ConceptCreate_WithSelfRelationship_RejectsWholeCreate()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();
        var document = KnowledgeDocument.New(
            new KnowledgeDocumentId(id),
            KnowledgeReference.Concept("api/self-link").Value!,
            KnowledgeDocumentKind.Concept,
            "# Self link",
            "Self link",
            "",
            [],
            [],
            "guidance",
            KnowledgeDocumentLifecycle.Stable,
            1,
            DateTimeOffset.UtcNow,
            null).Value!;
        using var scope = factory.CreateKnowledgeScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var store = scope.ServiceProvider.GetRequiredService<IKnowledgeCorpusStore>();

        var result = await unitOfWork.ExecuteAsync(cancellationToken =>
            store.CreateAsync(document, "knowledge API tests", [new KnowledgeConceptRelationship(id, "supports")],
                cancellationToken));

        Assert.True(result.IsFailure);
        using var missing = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fself-link");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("[{\"targetId\":\"not-a-guid\",\"relation\":\"supports\"}]")]
    [InlineData("[{\"targetId\":\"00000000-0000-0000-0000-000000000001\",\"relation\":\" \"}]")]
    public async Task ConceptCreate_WithMalformedRelationships_ReturnsBadRequest(string relationships)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = AgentPost(
            "/api/knowledge/concepts",
            $$"""{"reference":"concept:api/malformed-relationships","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","relationships":{{relationships}}}""");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var missing = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fmalformed-relationships");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task DocumentList_FiltersByExactSourcePathAndTag()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var concepts = new[]
        {
            ("concept:api/source-tag-match", "src/Matches.cs", "query-match"),
            ("concept:api/source-only-match", "src/Matches.cs", "other-tag"),
            ("concept:api/tag-only-match", "src/Other.cs", "query-match")
        };
        foreach (var (reference, sourcePath, tag) in concepts)
        {
            using var create = AgentPost(
                "/api/knowledge/concepts",
                JsonSerializer.Serialize(new
                {
                    reference,
                    markdown = "# Query filter",
                    title = "Query filter",
                    description = "",
                    type = "guidance",
                    tags = new[] { tag },
                    sources = new[] { new { resource = sourcePath } },
                    lifecycle = "stable"
                }));
            using var response = await client.SendAsync(create);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        using var bySource = await client.GetAsync(
            "/api/knowledge/documents?sourcePath=src%2FMatches.cs");
        Assert.Equal(HttpStatusCode.OK, bySource.StatusCode);
        using var bySourceJson = await JsonDocument.ParseAsync(await bySource.Content.ReadAsStreamAsync());
        Assert.Equal(2, bySourceJson.RootElement.GetProperty("items").GetArrayLength());

        using var byTag = await client.GetAsync("/api/knowledge/documents?tag=query-match");
        Assert.Equal(HttpStatusCode.OK, byTag.StatusCode);
        using var byTagJson = await JsonDocument.ParseAsync(await byTag.Content.ReadAsStreamAsync());
        Assert.Equal(2, byTagJson.RootElement.GetProperty("items").GetArrayLength());

        using var filtered = await client.GetAsync(
            "/api/knowledge/documents?sourcePath=src%2FMatches.cs&tag=query-match");

        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        using var filteredJson = await JsonDocument.ParseAsync(await filtered.Content.ReadAsStreamAsync());
        Assert.Equal(
            ["concept:api/source-tag-match"],
            filteredJson.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("reference").GetString()));
    }

    [Fact]
    public async Task ConceptCreateReadAndUpdate_RoundTripTypedFieldsAndReplaceLinks()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = AgentPost(
            "/api/knowledge/concepts",
            """
            {
              "reference":"concept:api/structured-fields",
              "markdown":"# Body only",
              "title":"Structured fields",
              "description":"A typed description.",
              "type":"guidance",
              "tags":["api","schema"],
              "sources":[{"resource":"docs/source.md","citationId":"source-1","title":"Source title"}],
              "lifecycle":"stable"
            }
            """);

        using var created = await client.SendAsync(create);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("\"1\"", created.Headers.ETag?.Tag);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var read = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fstructured-fields");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var readJson = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        var document = readJson.RootElement;
        Assert.Equal("# Body only", document.GetProperty("markdown").GetString());
        Assert.Equal("Structured fields", document.GetProperty("title").GetString());
        Assert.Equal("A typed description.", document.GetProperty("description").GetString());
        Assert.Equal("guidance", document.GetProperty("type").GetString());
        Assert.Equal(["api", "schema"], document.GetProperty("tags").EnumerateArray()
            .Select(tag => tag.GetString()));
        var source = Assert.Single(document.GetProperty("sources").EnumerateArray());
        Assert.Equal("docs/source.md", source.GetProperty("resource").GetString());
        Assert.Equal("source-1", source.GetProperty("citationId").GetString());
        Assert.Equal("Source title", source.GetProperty("title").GetString());
        Assert.False(document.TryGetProperty("metadata", out _));
        Assert.False(document.TryGetProperty("rawFrontmatter", out _));

        using var update = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """
            {
              "markdown":"Updated body",
              "title":"Updated title",
              "description":"Updated description.",
              "type":"reference",
              "tags":["updated"],
              "sources":[{"resource":"docs/other.md"}],
              "lifecycle":"draft"
            }
            """,
            "\"1\"");
        using var updated = await client.SendAsync(update);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("\"2\"", updated.Headers.ETag?.Tag);
        using var updatedRead = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fstructured-fields");
        using var updatedJson = await JsonDocument.ParseAsync(await updatedRead.Content.ReadAsStreamAsync());
        var updatedDocument = updatedJson.RootElement;
        Assert.Equal("Updated body", updatedDocument.GetProperty("markdown").GetString());
        Assert.Equal("Updated title", updatedDocument.GetProperty("title").GetString());
        Assert.Equal("Updated description.", updatedDocument.GetProperty("description").GetString());
        Assert.Equal("reference", updatedDocument.GetProperty("type").GetString());
        Assert.Equal(["updated"], updatedDocument.GetProperty("tags").EnumerateArray()
            .Select(tag => tag.GetString()));
        var updatedSource = Assert.Single(updatedDocument.GetProperty("sources").EnumerateArray());
        Assert.Equal("docs/other.md", updatedSource.GetProperty("resource").GetString());
        Assert.Equal(JsonValueKind.Null, updatedSource.GetProperty("citationId").ValueKind);
    }

    [Fact]
    public async Task CreateConcept_WithNullSourceLink_ReturnsBadRequestWithoutCreatingDocument()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = AgentPost(
            "/api/knowledge/concepts",
            """
            {
              "reference":"concept:api/null-source-create",
              "markdown":"# Invalid source",
              "title":"Invalid source",
              "description":"",
              "type":"guidance",
              "sources":[null]
            }
            """);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var missing = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fnull-source-create");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task UpdateConcept_WithNullSourceLink_ReturnsBadRequestWithoutChangingDocument()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/null-source-update","markdown":"# Original","title":"Original","description":"Before","type":"guidance","tags":["kept"],"sources":[{"resource":"docs/kept.md"}]}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var update = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Changed","title":"Changed","description":"After","type":"reference","tags":["changed"],"sources":[null]}""",
            "\"1\"");
        using var response = await client.SendAsync(update);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var current = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fnull-source-update");
        Assert.Equal("\"1\"", current.Headers.ETag?.Tag);
        using var currentJson = await JsonDocument.ParseAsync(await current.Content.ReadAsStreamAsync());
        var document = currentJson.RootElement;
        Assert.Equal("# Original", document.GetProperty("markdown").GetString());
        Assert.Equal("Original", document.GetProperty("title").GetString());
        Assert.Equal("Before", document.GetProperty("description").GetString());
        Assert.Equal("guidance", document.GetProperty("type").GetString());
        Assert.Equal(["kept"], document.GetProperty("tags").EnumerateArray()
            .Select(tag => tag.GetString()));
        Assert.Equal("docs/kept.md", Assert.Single(document.GetProperty("sources").EnumerateArray())
            .GetProperty("resource").GetString());
    }

    [Fact]
    public async Task ConceptCreateBrowseAndRead_ExposeOriginalContentAndCompleteness()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/browse","markdown":"# Browse\nThe version changes once per unit of work.","title":"Browse","description":"","type":"guidance","lifecycle":"stable"}""");

        using var created = await client.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("\"1\"", created.Headers.ETag?.Tag);

        using var read = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fbrowse");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        using var document = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.True(document.RootElement.GetProperty("isComplete").GetBoolean());
        Assert.Contains("The version changes once per unit of work.",
            document.RootElement.GetProperty("markdown").GetString());
        Assert.Equal("concept:api/browse", document.RootElement.GetProperty("reference").GetString());

        using var range = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fbrowse&firstLine=1&lastLine=1");
        Assert.Equal(HttpStatusCode.OK, range.StatusCode);
        using var rangeJson = await JsonDocument.ParseAsync(await range.Content.ReadAsStreamAsync());
        var continuation = rangeJson.RootElement.GetProperty("continuationToken").GetString();
        Assert.NotNull(continuation);
        using var nextRange = await client.GetAsync(
            $"/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fbrowse&continuationToken={Uri.EscapeDataString(continuation!)}");
        Assert.Equal(HttpStatusCode.OK, nextRange.StatusCode);
        using var nextRangeJson = await JsonDocument.ParseAsync(await nextRange.Content.ReadAsStreamAsync());
        Assert.Equal(2, nextRangeJson.RootElement.GetProperty("firstLine").GetInt32());
        Assert.Equal(1, nextRangeJson.RootElement.GetProperty("revision").GetInt32());

        using var list = await client.GetAsync("/api/knowledge/documents?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var listJson = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal("concept:api/browse",
            Assert.Single(listJson.RootElement.GetProperty("items").EnumerateArray())
                .GetProperty("reference").GetString());
    }

    [Fact]
    public async Task ConceptWrites_DoNotProjectMarkdownLinksFootnotesOrNestedPaths()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:nested/no-edges","markdown":"# No edges\n[Target](../../../src/nested/Target.cs)\n\n[^source]\n\n[^source]: ../../../src/nested/Source.cs","title":"No edges","description":"","type":"guidance","lifecycle":"stable"}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var firstQuery = AgentPost(
            "/api/knowledge/relationships/query",
            """{"reference":"concept:nested/no-edges","direction":"outgoing"}""");
        using var firstRelationships = await client.SendAsync(firstQuery);
        Assert.Equal(HttpStatusCode.OK, firstRelationships.StatusCode);
        using var firstJson = await JsonDocument.ParseAsync(await firstRelationships.Content.ReadAsStreamAsync());
        Assert.Empty(firstJson.RootElement.GetProperty("items").EnumerateArray());

        using var update = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Updated\n[Other](../../nested/Other.md)\n\n[^note]\n\n[^note]: ../../src/Other.cs","title":"Updated","description":"","type":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var updated = await client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        using var secondQuery = AgentPost(
            "/api/knowledge/relationships/query",
            """{"reference":"concept:nested/no-edges","direction":"outgoing"}""");
        using var secondRelationships = await client.SendAsync(secondQuery);
        Assert.Equal(HttpStatusCode.OK, secondRelationships.StatusCode);
        using var secondJson = await JsonDocument.ParseAsync(await secondRelationships.Content.ReadAsStreamAsync());
        Assert.Empty(secondJson.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ConceptWriteEndpoints_RequireRevisionsAndKeepOldReferencesReadable()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/write-flow","markdown":"# Original","title":"Original","description":"Initial","type":"guidance","lifecycle":"stable"}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.Equal("\"1\"", create.Headers.ETag?.Tag);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var duplicate = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/write-flow","markdown":"# Duplicate","title":"Duplicate","description":"","type":"guidance","lifecycle":"stable"}"""));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var update = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Updated","title":"Updated","description":"Changed","type":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var updated = await client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("\"2\"", updated.Headers.ETag?.Tag);

        using var move = AgentPost(
            $"/api/knowledge/concepts/{id:D}/move",
            """{"newReference":"concept:api/renamed-flow"}""");
        move.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        using var moved = await client.SendAsync(move);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal("\"3\"", moved.Headers.ETag?.Tag);

        using var oldReference = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Fwrite-flow");
        Assert.Equal(HttpStatusCode.OK, oldReference.StatusCode);
        using var oldJson = await JsonDocument.ParseAsync(await oldReference.Content.ReadAsStreamAsync());
        Assert.Equal("concept:api/renamed-flow", oldJson.RootElement.GetProperty("reference").GetString());
        Assert.Equal("Updated", oldJson.RootElement.GetProperty("title").GetString());
        Assert.Equal("Changed", oldJson.RootElement.GetProperty("description").GetString());

        using var stale = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Stale","title":"Stale","description":"","type":"guidance","lifecycle":"stable"}""",
            "\"2\"");
        using var staleResponse = await client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleResponse.StatusCode);
    }

    [Fact]
    public async Task ConcurrentConceptUpdates_RejectOneStaleRevision()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/concurrent-flow","markdown":"# Original","title":"Original","description":"","type":"guidance","lifecycle":"stable"}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var first = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# First","title":"First","description":"","type":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var second = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Second","title":"Second","description":"","type":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        var responses = await Task.WhenAll(client.SendAsync(first), client.SendAsync(second));
        var results = await Task.WhenAll(responses.Select(async response =>
            (response.StatusCode, Body: await response.Content.ReadAsStringAsync())));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.True(
            responses.Count(response => response.StatusCode == HttpStatusCode.PreconditionFailed) == 1,
            string.Join(Environment.NewLine, results.Select(result => $"{result.StatusCode}: {result.Body}")));
        foreach (var response in responses)
            response.Dispose();
    }

    [Fact]
    public async Task ReviewEndpoints_ListConceptsAndRecordRevisionBoundFindings()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(AgentPost(
            "/api/knowledge/concepts",
            """{"reference":"concept:api/review-endpoint","markdown":"# Review me","title":"Review me","description":"","type":"guidance"}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var queueResponse = await client.GetAsync("/api/knowledge/reviews/queue?pageSize=10");
        Assert.Equal(HttpStatusCode.OK, queueResponse.StatusCode);
        using var queueJson = await JsonDocument.ParseAsync(await queueResponse.Content.ReadAsStreamAsync());
        var item = Assert.Single(queueJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("concept:api/review-endpoint", item.GetProperty("reference").GetString());
        Assert.True(item.GetProperty("lastReviewedAt").ValueKind is JsonValueKind.Null);

        using var missingPrecondition = AgentPost(
            $"/api/knowledge/concepts/{id:D}/reviews",
            """{"outcome":"accurate","summary":"Code supports this concept.","findings":[]}""");
        using var missingResponse = await client.SendAsync(missingPrecondition);
        Assert.Equal((HttpStatusCode)428, missingResponse.StatusCode);

        using var review = AgentPost(
            $"/api/knowledge/concepts/{id:D}/reviews",
            """{"outcome":"accurate","summary":"Code supports this concept.","findings":[]}""");
        review.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var reviewResponse = await client.SendAsync(review);
        Assert.Equal(HttpStatusCode.OK, reviewResponse.StatusCode);
        Assert.Equal("\"1\"", reviewResponse.Headers.ETag?.Tag);
        using var reviewJson = await JsonDocument.ParseAsync(await reviewResponse.Content.ReadAsStreamAsync());
        Assert.Equal(1, reviewJson.RootElement.GetProperty("reviewedRevision").GetInt32());
        Assert.Equal("accurate", reviewJson.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("agent", reviewJson.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
        Assert.NotEqual(Guid.Empty, reviewJson.RootElement.GetProperty("id").GetGuid());

        using var update = AgentPut(
            $"/api/knowledge/concepts/{id:D}",
            """{"markdown":"# Revised","title":"Revised","description":"","type":"guidance","lifecycle":"stable"}""",
            "\"1\"");
        using var updateResponse = await client.SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);

        using var staleReview = AgentPost(
            $"/api/knowledge/concepts/{id:D}/reviews",
            """{"outcome":"accurate","summary":"Stale review.","findings":[]}""");
        staleReview.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var staleResponse = await client.SendAsync(staleReview);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleResponse.StatusCode);
    }

    private static string AddAttribution(string body)
    {
        var root = JsonNode.Parse(body)!.AsObject();
        root["attribution"] ??= JsonSerializer.SerializeToNode(new { kind = "agent", label = "knowledge API tests" });
        return root.ToJsonString();
    }

    private static HttpRequestMessage AgentPost(string path, string body)
    {
        if (path.StartsWith("/api/knowledge/concepts", StringComparison.Ordinal))
            body = AddAttribution(body);
        return new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    private static HttpRequestMessage AgentPut(string path, string body, string ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, path)
        {
            Content = new StringContent(AddAttribution(body), Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }
}
