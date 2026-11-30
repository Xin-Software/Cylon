using System.Net;
using System.Text;
using System.Text.Json;
using Cylon.Application.Auditing;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Knowledge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Xin.Libs.Framework;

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
        var creatorLabel = $"{kind} creator";
        var updaterLabel = $"{kind} updater";
        var moverLabel = $"{kind} mover";
        var createBody = $$$"""
            {"reference":"concept:api/{{{kind}}}-caller-flow","markdown":"# Original","title":"Original","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}","label":"{{{creatorLabel}}}"}}
            """;

        using var create = await client.SendAsync(Request(HttpMethod.Post, Concepts, createBody));

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.Equal("\"1\"", create.Headers.ETag?.Tag);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();
        var originalReference = createdJson.RootElement.GetProperty("reference").GetString();
        Assert.StartsWith($"concept:api/{kind}-caller-flow", originalReference, StringComparison.Ordinal);
        AssertCallerAudit(await ReadAuditAsync(factory), kind, creatorLabel);

        using var update = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            $$$"""{"markdown":"# Updated","title":"Updated","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}","label":"{{{updaterLabel}}}"}}""",
            "\"1\""));

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal("\"2\"", update.Headers.ETag?.Tag);
        AssertCallerAudit(await ReadAuditAsync(factory), kind, $"{kind} updater");

        using var noOpUpdate = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            $$$"""{"markdown":"# Updated","title":"Updated","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}","label":"{{{kind}}} no-op"}}""",
            "\"2\""));

        Assert.Equal(HttpStatusCode.OK, noOpUpdate.StatusCode);
        Assert.Equal("\"2\"", noOpUpdate.Headers.ETag?.Tag);
        Assert.Equal(2, (await ReadAuditAsync(factory)).Count);

        using var staleUpdate = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            $$$"""{"markdown":"# Stale","title":"Stale","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}"}}""",
            "\"1\""));
        await AssertProblemAsync(staleUpdate, HttpStatusCode.PreconditionFailed, "stale_knowledge_revision");

        using var missingIfMatch = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            $$$"""{"markdown":"# Missing precondition","title":"Missing","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}"}}"""));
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
            $$$"""{"newReference":"concept:api/{{{kind}}}-caller-moved","attribution":{"kind":"{{{kind}}}","label":"{{{moverLabel}}}"}}""",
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
        var historyItems = historyJson.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal([3, 2, 1], historyItems.Select(item => item.GetProperty("revision").GetInt32()));
        Assert.Equal([moverLabel, updaterLabel, creatorLabel],
            historyItems.Select(item => item.GetProperty("attribution").GetProperty("label").GetString()));
        Assert.All(historyItems, item =>
        {
            var attribution = item.GetProperty("attribution");
            Assert.Equal(kind, attribution.GetProperty("kind").GetString());
            Assert.Equal("caller", attribution.GetProperty("source").GetString());
            Assert.Equal("unknown", item.GetProperty("actor").GetString());
        });

        using var duplicate = await client.SendAsync(Request(
            HttpMethod.Post,
            Concepts,
            $$$"""{"reference":"concept:api/{{{kind}}}-caller-moved","markdown":"# Duplicate","title":"Duplicate","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"{{{kind}}}"}}"""));
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "knowledge_conflict");
        Assert.Equal(3, (await ReadAuditAsync(factory)).Count);
    }

    [Fact]
    public async Task RevisionHistory_UsesExplicitUnknownForLegacyActorRecords()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var actorId = Guid.NewGuid();
        using (var scope = factory.CreateKnowledgeScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
                .SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                    new(
                        "concept:api/legacy-history-attribution",
                        "# Legacy revision",
                        "Legacy history",
                        "",
                        "guidance",
                        [],
                        [],
                        KnowledgeLifecycle.Stable,
                        new MutationContext(actorId, DateTimeOffset.UtcNow)));
            Assert.True(result.IsSuccess, result.Error?.ToString());
        }

        using var history = await client.GetAsync(
            "/api/knowledge/documents/by-reference/revisions?reference=concept%3Aapi%2Flegacy-history-attribution");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using var historyJson = await JsonDocument.ParseAsync(await history.Content.ReadAsStreamAsync());
        var revision = Assert.Single(historyJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(actorId.ToString("D"), revision.GetProperty("actor").GetString());
        var attribution = revision.GetProperty("attribution");
        Assert.Equal("unknown", attribution.GetProperty("kind").GetString());
        Assert.Null(attribution.GetProperty("label").GetString());
        Assert.Equal("legacy", attribution.GetProperty("source").GetString());
    }

    [Fact]
    public async Task ConceptCreate_AllowsAnOmittedCallerLabel()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var create = await client.SendAsync(Request(
            HttpMethod.Post,
            Concepts,
            """{"reference":"concept:api/label-optional","markdown":"# Label optional","title":"Label optional","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human"}}"""));

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var entry = Assert.Single(await ReadAuditAsync(factory));
        Assert.Equal(Cylon.Domain.AttributionKind.Human, entry.Attribution.Kind);
        Assert.Null(entry.Attribution.Label);
    }

    [Fact]
    public async Task InvalidAttributionAndLegacyFields_FailBeforeConceptWrites()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var invalidBodies = new[]
        {
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable"}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":null}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":null}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":7}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":" "}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"Human"}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":null}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":" "}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":3}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human"},"Attribution":{"kind":"agent"}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human","Kind":"agent"}}""",
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":"first","Label":"second"}}"""
        };

        foreach (var body in invalidBodies)
        {
            using var response = await client.SendAsync(Request(HttpMethod.Post, Concepts, body));
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_attribution");
        }

        using var nestedLegacyField = await client.SendAsync(Request(
            HttpMethod.Post,
            Concepts,
            """{"reference":"concept:api/invalid","markdown":"# Invalid","title":"Invalid","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human"},"metadataExtra":{"EXecutorID":"old"}}"""));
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
            """{"reference":"concept:api/invalid-write","markdown":"# Original","title":"Original","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":"creator"}}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await create.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();
        var originalAuditCount = (await ReadAuditAsync(factory)).Count;

        using var invalidUpdate = await client.SendAsync(Request(
            HttpMethod.Put,
            $"{Concepts}/{id:D}",
            """{"markdown":"# Changed","title":"Changed","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"agent","label":" "}}""",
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
        using var create = await client.SendAsync(Request(
            HttpMethod.Post,
            Concepts,
            """{"reference":"concept:api/query-test","markdown":"# Query test","title":"Query test","description":"","type":"guidance","lifecycle":"stable","attribution":{"kind":"human","label":"test writer"}}"""));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var auditCount = (await ReadAuditAsync(factory)).Count;

        var queries = new (string Path, string Body)[]
        {
            ("/api/knowledge/search", """{"text":"_baseVersion","mode":"literal","pageSize":10}"""),
            ("/api/knowledge/relationships/query", """{"reference":"concept:api/query-test","direction":"outgoing"}"""),
            ("/api/knowledge/relationships/history", """{"reference":"concept:api/query-test","direction":"both","pageSize":10}"""),
            ("/api/knowledge/relationships/source-impact", """{"sourceReference":"source:src/Cylon.Domain/WorkItems/WorkItem.cs","maxDepth":0}"""),
            ("/api/knowledge/relationships/path", """{"fromReference":"concept:api/query-test","toReference":"source:src/Cylon.Domain/WorkItems/WorkItem.cs","relation":"derived_from"}"""),
            ("/api/knowledge/relationships/shared-sources", """{"reference":"concept:api/query-test","pageSize":10}""")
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
        using var scope = factory.CreateKnowledgeScope();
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
