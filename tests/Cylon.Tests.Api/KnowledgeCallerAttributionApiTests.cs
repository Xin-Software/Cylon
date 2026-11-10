using System.Net;
using System.Text;
using System.Text.Json;
using Cylon.Application.Auditing;
using Microsoft.Extensions.DependencyInjection;

namespace Cylon.Tests.Api;

public sealed class KnowledgeCallerAttributionApiTests
{
    private const string Concepts = "/api/knowledge/concepts";

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task ConceptWrites_UseCallerAttributionAndPreserveRevisionAndNoOpBehavior(string kind)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var createBody = $$$"""
            {"reference":"concept:api/{{{kind}}}-caller-flow","markdown":"# Original","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}","label":"{{{kind}}} creator"}}
            """;

        using var create = await client.SendAsync(Request(HttpMethod.Post, Concepts, createBody));

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.Equal("\"1\"", create.Headers.ETag?.Tag);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();
        var originalReference = createdJson.RootElement.GetProperty("reference").GetString();
        Assert.StartsWith($"concept:api/{kind}-caller-flow", originalReference, StringComparison.Ordinal);
        AssertCallerAudit(await ReadAuditAsync(factory), kind, $"{kind} creator");

        using var update = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            $$$"""{"markdown":"# Updated","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}","label":"{{{kind}}} updater"}}""",
            "\"1\""));

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("\"2\"", update.Headers.ETag?.Tag);
        AssertCallerAudit(await ReadAuditAsync(factory), kind, $"{kind} updater");

        using var noOpUpdate = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            $$$"""{"markdown":"# Updated","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}","label":"{{{kind}}} no-op"}}""",
            "\"2\""));

        Assert.Equal(HttpStatusCode.OK, noOpUpdate.StatusCode);
        Assert.Equal("\"2\"", noOpUpdate.Headers.ETag?.Tag);
        Assert.Equal(2, (await ReadAuditAsync(factory)).Count);

        using var staleUpdate = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            $$$"""{"markdown":"# Stale","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}"}}""",
            "\"1\""));
        await AssertProblemAsync(staleUpdate, HttpStatusCode.PreconditionFailed, "stale_knowledge_revision");

        using var missingIfMatch = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            $$$"""{"markdown":"# Missing precondition","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}"}}"""));
        await AssertProblemAsync(missingIfMatch, HttpStatusCode.PreconditionRequired, "precondition_required");

        using var malformedIfMatch = await client.SendAsync(Request(
            HttpMethod.Post,
            $"{Concepts}/{id:D}/move",
            $$$"""{"newReference":"concept:api/ignored","attribution":{"kind":"{{{kind}}}"}}""",
            "*"));
        await AssertProblemAsync(malformedIfMatch, HttpStatusCode.BadRequest, "invalid_precondition");

        using var noOpMove = await client.SendAsync(Request(
            HttpMethod.Post,
            $"{Concepts}/{id:D}/move",
            $$$"""{"newReference":"concept:api/{{{kind}}}-caller-flow","attribution":{"kind":"{{{kind}}}","label":"{{{kind}}} no-op"}}""",
            "\"2\""));
        Assert.Equal(HttpStatusCode.OK, noOpMove.StatusCode);
        Assert.Equal("\"2\"", noOpMove.Headers.ETag?.Tag);
        Assert.Equal(2, (await ReadAuditAsync(factory)).Count);

        using var move = await client.SendAsync(Request(
            HttpMethod.Post,
            $"{Concepts}/{id:D}/move",
            $$$"""{"newReference":"concept:api/{{{kind}}}-caller-moved","attribution":{"kind":"{{{kind}}}","label":"{{{kind}}} mover"}}""",
            "\"2\""));

        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        Assert.Equal("\"3\"", move.Headers.ETag?.Tag);
        using var movedJson = await JsonDocument.ParseAsync(await move.Content.ReadAsStreamAsync());
        Assert.Equal($"concept:api/{kind}-caller-moved", movedJson.RootElement.GetProperty("reference").GetString());
        AssertCallerAudit(await ReadAuditAsync(factory), kind, $"{kind} mover");

        using var oldReference = await client.GetAsync(
            $"/api/knowledge/documents/by-reference?reference={Uri.EscapeDataString(originalReference!)}");
        Assert.Equal(HttpStatusCode.OK, oldReference.StatusCode);
        using var history = await client.GetAsync(
            $"/api/knowledge/documents/by-reference/revisions?reference={Uri.EscapeDataString(originalReference!)}");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        Assert.Equal(3, historyJson.RootElement.GetProperty("items").GetArrayLength());

        using var duplicate = await client.SendAsync(Request(
            HttpMethod.Post,
            Concepts,
            $$$"""{"reference":"concept:api/{{{kind}}}-caller-moved","markdown":"# Duplicate","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}"}}"""));
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "knowledge_conflict");
        Assert.Equal(3, (await ReadAuditAsync(factory)).Count);
    }

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task Import_UsesCallerAttributionAndDoesNotAuditUnchangedDocuments(string kind)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var first = await client.SendAsync(Request(
            HttpMethod.Post,
            "/api/knowledge/imports",
            $$$"""{"attribution":{"kind":"{{{kind}}}","label":"{{{kind}}} importer"}}"""));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstJson = await JsonDocument.ParseAsync(await first.Content.ReadAsStreamAsync());
        Assert.True(firstJson.RootElement.GetProperty("importedDocuments").GetInt32() > 0);
        var auditAfterImport = await ReadAuditAsync(factory);
        Assert.NotEmpty(auditAfterImport);
        Assert.All(auditAfterImport, entry =>
        {
            Assert.Equal(kind, entry.Attribution.Kind.ToString().ToLowerInvariant());
            Assert.Equal($"{kind} importer", entry.Attribution.Label);
            Assert.Null(entry.ActorId);
            Assert.Equal(2, entry.SchemaVersion);
        });

        using var unchanged = await client.SendAsync(Request(
            HttpMethod.Post,
            "/api/knowledge/imports",
            $$$"""{"attribution":{"kind":"{{{kind}}}","label":"{{{kind}}} no-op importer"}}"""));

        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        using var unchangedJson = await JsonDocument.ParseAsync(await unchanged.Content.ReadAsStreamAsync());
        Assert.True(unchangedJson.RootElement.GetProperty("unchangedDocuments").GetInt32() > 0);
        Assert.Equal(auditAfterImport.Count, (await ReadAuditAsync(factory)).Count);
    }

    [Fact]
    public async Task ConceptCreate_AllowsAnOmittedCallerLabel()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var create = await client.SendAsync(Request(
            HttpMethod.Post,
            Concepts,
            """{"reference":"concept:api/label-optional","markdown":"# Label optional","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human"}}"""));

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var entry = Assert.Single(await ReadAuditAsync(factory));
        Assert.Equal(Cylon.Domain.AttributionKind.Human, entry.Attribution.Kind);
        Assert.Null(entry.Attribution.Label);
    }

    [Fact]
    public async Task InvalidAttributionAndLegacyFields_FailBeforeImportOrConceptWrites()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var invalidBodies = new[]
        {
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable"}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":null}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":null}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":7}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":" "}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"Human"}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":null}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":" "}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":3}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human"},"Attribution":{"kind":"agent"}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human","Kind":"agent"}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":"first","Label":"second"}}"""
        };

        foreach (var body in invalidBodies)
        {
            using var response = await client.SendAsync(Request(HttpMethod.Post, Concepts, body));
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_attribution");
        }

        using var importWithoutAttribution = await client.SendAsync(
            Request(HttpMethod.Post, "/api/knowledge/imports", """{"confirm":true}"""));
        await AssertProblemAsync(importWithoutAttribution, HttpStatusCode.BadRequest, "invalid_attribution");

        using var importWithLegacyField = await client.SendAsync(
            Request(HttpMethod.Post, "/api/knowledge/imports", """{"attribution":{"kind":"human"},"ActorId":"old"}"""));
        await AssertProblemAsync(importWithLegacyField, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");

        using var nestedLegacyField = await client.SendAsync(Request(
            HttpMethod.Post,
            Concepts,
            """{"reference":"concept:api/invalid","markdown":"# Invalid","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human"},"metadataExtra":{"EXecutorID":"old"}}"""));
        await AssertProblemAsync(nestedLegacyField, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");

        using var list = await client.GetAsync("/api/knowledge/documents");
        using var listJson = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Empty(listJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Empty(await ReadAuditAsync(factory));
    }

    [Fact]
    public async Task InvalidUpdateAndMove_KeepRevisionAndAuditUnchanged()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var create = await client.SendAsync(Request(
            HttpMethod.Post,
            Concepts,
            """{"reference":"concept:api/invalid-write","markdown":"# Original","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":"creator"}}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();
        var originalAuditCount = (await ReadAuditAsync(factory)).Count;

        using var invalidUpdate = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            """{"markdown":"# Changed","metadata":{},"conceptType":"guidance","lifecycle":"stable","attribution":{"kind":"agent","label":" "}}""",
            "\"1\""));
        await AssertProblemAsync(invalidUpdate, HttpStatusCode.BadRequest, "invalid_attribution");

        using var invalidMove = await client.SendAsync(Request(
            HttpMethod.Post,
            $"{Concepts}/{id:D}/move",
            """{"newReference":"concept:api/changed","attribution":{"kind":"agent"},"nested":{"reviewerId":"old"}}""",
            "\"1\""));
        await AssertProblemAsync(invalidMove, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");

        using var current = await client.GetAsync(
            "/api/knowledge/documents/by-reference?reference=concept%3Aapi%2Finvalid-write");
        Assert.Equal("\"1\"", current.Headers.ETag?.Tag);
        using var currentJson = await JsonDocument.ParseAsync(await current.Content.ReadAsStreamAsync());
        Assert.Equal("# Original", currentJson.RootElement.GetProperty("markdown").GetString());
        using var history = await client.GetAsync(
            "/api/knowledge/documents/by-reference/revisions?reference=concept%3Aapi%2Finvalid-write");
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        Assert.Single(historyJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(originalAuditCount, (await ReadAuditAsync(factory)).Count);
    }

    [Fact]
    public async Task QueryOnlyPostEndpoints_AcceptOriginWithoutClientAttribution()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var import = await client.SendAsync(Request(
            HttpMethod.Post,
            "/api/knowledge/imports",
            """{"attribution":{"kind":"human","label":"test importer"}}"""));
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        var auditCount = (await ReadAuditAsync(factory)).Count;

        var queries = new (string Path, string Body)[]
        {
            ("/api/knowledge/search", """{"text":"_baseVersion","mode":"literal","pageSize":10}"""),
            ("/api/knowledge/relationships/query", """{"reference":"concept:domain/work-item-versioning","direction":"outgoing"}"""),
            ("/api/knowledge/relationships/history", """{"reference":"concept:domain/work-item-versioning","direction":"both","pageSize":10}"""),
            ("/api/knowledge/relationships/source-impact", """{"sourceReference":"source:src/Cylon.Domain/WorkItems/WorkItem.cs","maxDepth":0}"""),
            ("/api/knowledge/relationships/path", """{"fromReference":"concept:domain/work-item-versioning","toReference":"source:src/Cylon.Domain/WorkItems/WorkItem.cs","relation":"derived_from"}"""),
            ("/api/knowledge/relationships/shared-sources", """{"reference":"concept:domain/work-item-versioning","pageSize":10}""")
        };

        foreach (var (path, body) in queries)
        {
            using var response = await client.SendAsync(Request(HttpMethod.Post, path, body));
            Assert.True(response.StatusCode == HttpStatusCode.OK,
                $"{path} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(auditCount, (await ReadAuditAsync(factory)).Count);
    }

    private static HttpRequestMessage Request(
        HttpMethod method,
        string path,
        string body,
        string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static async Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(ApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync();
    }

    private static void AssertCallerAudit(IReadOnlyList<AuditEntry> entries, string kind, string label)
    {
        var entry = Assert.Single(entries, item => item.Attribution.Label == label);
        Assert.Equal(kind, entry.Attribution.Kind.ToString().ToLowerInvariant());
        Assert.Equal(label, entry.Attribution.Label);
        Assert.Equal(Cylon.Domain.AttributionSource.Caller, entry.Attribution.Source);
        Assert.Null(entry.ActorId);
        Assert.Equal(2, entry.SchemaVersion);
    }

    private static async Task AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }
}
