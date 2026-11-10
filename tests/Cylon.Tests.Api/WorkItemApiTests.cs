using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cylon.Application.Auditing;
using Microsoft.Extensions.DependencyInjection;

namespace Cylon.Tests.Api;

public sealed class WorkItemApiTests
{
    private const string Root = "/api/work-items";

    [Fact]
    public async Task CreateAndRead_ReturnsLocationEtagAndStringEnums()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var create = Mutation(HttpMethod.Post, Root, """
            {"title":"First item","description":"An API item","kind":"general"}
            """, includeVersion: false);
        using var created = await client.SendAsync(create);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();
        Assert.Equal($"{Root}/{id}", created.Headers.Location?.OriginalString);

        using var read = await client.GetAsync($"{Root}/{id}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal("backlog", item.RootElement.GetProperty("status").GetString());
        Assert.Equal("general", item.RootElement.GetProperty("kind").GetString());
        Assert.Equal(id, item.RootElement.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task List_ReturnsPagedShapeAndAppliesFilters()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var generalId = await CreateItemAsync(client, "General", "general");
        await CreateItemAsync(client, "Discovery", "discovery");
        await CreateItemAsync(client, "Another", "general");

        using var firstPage = await client.GetAsync($"{Root}?page=1&pageSize=2");
        using var firstJson = await JsonDocument.ParseAsync(await firstPage.Content.ReadAsStreamAsync());
        Assert.Equal(2, firstJson.RootElement.GetProperty("pageSize").GetInt32());
        Assert.Equal(3, firstJson.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, firstJson.RootElement.GetProperty("totalPages").GetInt32());

        using var secondPage = await client.GetAsync($"{Root}?page=2&pageSize=2");
        using var secondJson = await JsonDocument.ParseAsync(await secondPage.Content.ReadAsStreamAsync());
        Assert.Single(secondJson.RootElement.GetProperty("items").EnumerateArray());

        using var filtered = await client.GetAsync($"{Root}?kind=general");
        using var filteredJson = await JsonDocument.ParseAsync(await filtered.Content.ReadAsStreamAsync());
        var filteredItems = filteredJson.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, filteredItems.Length);
        Assert.Contains(filteredItems, item => item.GetProperty("id").GetGuid() == generalId);
        Assert.All(filteredItems, item => Assert.Equal("general", item.GetProperty("kind").GetString()));
    }

    [Fact]
    public async Task List_RejectsInvalidPageValues()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var invalidPage = await client.GetAsync($"{Root}?page=0");
        await AssertProblemAsync(invalidPage, HttpStatusCode.BadRequest, "invalid_request");

        using var oversizedPage = await client.GetAsync($"{Root}?pageSize=101");
        await AssertProblemAsync(oversizedPage, HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task List_FiltersByStatusAndParentAndOrdersByNewestFirst()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var rootId = await CreateItemAsync(client, "Root");
        var referenceId = Guid.NewGuid();

        using var ready = Mutation(HttpMethod.Post, $"{Root}/{rootId}/ready", "{}", "\"1\"");
        using var readyResponse = await client.SendAsync(ready);
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);

        using var decomposition = Mutation(HttpMethod.Post, $"{Root}/{rootId}/decomposition",
            $$"""
            {"children":[{"referenceId":"{{referenceId}}","parentId":"{{rootId}}","title":"Child",
            "description":"A child item","kind":"general","dependencies":[],"verificationCriteria":[]}]}
            """, "\"2\"");
        using var decompositionResponse = await client.SendAsync(decomposition);
        Assert.Equal(HttpStatusCode.OK, decompositionResponse.StatusCode);
        using var childIds = await JsonDocument.ParseAsync(await decompositionResponse.Content.ReadAsStreamAsync());
        var childId = childIds.RootElement.GetProperty("ids")[0].GetGuid();

        using var byStatus = await client.GetAsync($"{Root}?status=ready");
        using var statusJson = await JsonDocument.ParseAsync(await byStatus.Content.ReadAsStreamAsync());
        Assert.Contains(
            statusJson.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == rootId);

        using var byParent = await client.GetAsync($"{Root}?parentId={rootId}");
        using var parentJson = await JsonDocument.ParseAsync(await byParent.Content.ReadAsStreamAsync());
        var children = parentJson.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Single(children);
        Assert.Equal(childId, children[0].GetProperty("id").GetGuid());

        using var ordered = await client.GetAsync(Root);
        using var orderedJson = await JsonDocument.ParseAsync(await ordered.Content.ReadAsStreamAsync());
        var items = orderedJson.RootElement.GetProperty("items").EnumerateArray().ToArray();
        for (var index = 1; index < items.Length; index++)
        {
            var previousCreated = items[index - 1].GetProperty("createdAt").GetDateTimeOffset();
            var currentCreated = items[index].GetProperty("createdAt").GetDateTimeOffset();
            Assert.True(previousCreated >= currentCreated);
        }
    }

    [Fact]
    public async Task Mutations_RequireAndValidateIfMatch()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var missing = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", includeVersion: false);
        using var missingResponse = await client.SendAsync(missing);
        await AssertProblemAsync(missingResponse, HttpStatusCode.PreconditionRequired, "precondition_required");

        foreach (var tag in new[]
                 {
                     "*", "W/\"1\"", "1", "\"0\"", "\"01\"", "\"a\"", "\"1\", \"2\"",
                     "\"2147483648\"", "\"9999999999999999999999999999999999999999\""
                 })
        {
            using var invalid = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", tag);
            using var response = await client.SendAsync(invalid);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_precondition");
        }

        using var maxVersion = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"2147483647\"");
        using var maxVersionResponse = await client.SendAsync(maxVersion);
        await AssertProblemAsync(maxVersionResponse, HttpStatusCode.PreconditionFailed, "stale_version");

        using var stale = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"2\"");
        using var staleResponse = await client.SendAsync(stale);
        await AssertProblemAsync(staleResponse, HttpStatusCode.PreconditionFailed, "stale_version");
    }

    [Fact]
    public async Task Ready_NoOpDoesNotCreateAnotherAuditEntry()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var first = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"1\"");
        using var firstResponse = await client.SendAsync(first);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        using var second = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"2\"");
        using var secondResponse = await client.SendAsync(second);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.Equal(id, await ReadResponseIdAsync(secondResponse));

        using var scope = factory.Services.CreateScope();
        var auditLog = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        Assert.Equal(2, (await auditLog.ReadAllAsync()).Count);
    }

    [Fact]
    public async Task Cancel_MapsDomainValidationWithoutLeakingMessages()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var cancel = Mutation(HttpMethod.Post, $"{Root}/{id}/cancel", """{"reason":" "}""", "\"1\"");
        using var response = await client.SendAsync(cancel);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task Cancel_WithReasonReturnsIdentifier()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var cancel = Mutation(HttpMethod.Post, $"{Root}/{id}/cancel", """{"reason":"No longer needed"}""", "\"1\"");
        using var response = await client.SendAsync(cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, await ReadResponseIdAsync(response));
    }

    [Fact]
    public async Task Dependencies_ReplacesCollectionAndReturnsIdentifier()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var itemId = await CreateItemAsync(client);
        var dependencyId = await CreateItemAsync(client, "Prerequisite");

        using var set = Mutation(HttpMethod.Put, $"{Root}/{itemId}/dependencies",
            $$"""{"dependencies":["{{dependencyId}}"]}""", "\"1\"");
        using var response = await client.SendAsync(set);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(itemId, await ReadResponseIdAsync(response));
        using var read = await client.GetAsync($"{Root}/{itemId}");
        using var json = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal(dependencyId, json.RootElement.GetProperty("dependencies")[0].GetGuid());
    }

    [Fact]
    public async Task VerificationCriteria_RejectsIntegerEnumsAndAcceptsStrings()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);
        var criterionId = Guid.NewGuid();

        using var numeric = Mutation(HttpMethod.Put, $"{Root}/{id}/verification-criteria",
            $$"""{"verificationCriteria":[{"id":"{{criterionId}}","description":"Check","verificationMethod":10}]}""",
            "\"1\"");
        using var numericResponse = await client.SendAsync(numeric);
        await AssertProblemAsync(numericResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var nullCriterion = Mutation(HttpMethod.Put, $"{Root}/{id}/verification-criteria",
            """{"verificationCriteria":[null]}""", "\"1\"");
        using var nullCriterionResponse = await client.SendAsync(nullCriterion);
        await AssertProblemAsync(nullCriterionResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var set = Mutation(HttpMethod.Put, $"{Root}/{id}/verification-criteria",
            $$"""{"verificationCriteria":[{"id":"{{criterionId}}","description":"Check","verificationMethod":"manual"}]}""",
            "\"1\"");
        using var response = await client.SendAsync(set);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var read = await client.GetAsync($"{Root}/{id}");
        using var item = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        var criterion = Assert.Single(item.RootElement.GetProperty("verificationCriteria").EnumerateArray());
        Assert.Equal(criterionId, criterion.GetProperty("id").GetGuid());
        Assert.Equal("manual", criterion.GetProperty("verificationMethod").GetString());
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(item.RootElement.GetRawText(),
            Assert.Single(page.RootElement.GetProperty("items").EnumerateArray()).GetRawText());
    }

    [Fact]
    public async Task Decomposition_ReturnsGeneratedChildIds()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var parentId = await CreateItemAsync(client);
        var referenceId = Guid.NewGuid();

        using var decompose = Mutation(HttpMethod.Post, $"{Root}/{parentId}/decomposition",
            $$"""
            {"children":[{"referenceId":"{{referenceId}}","parentId":"{{parentId}}","title":"Child",
            "description":"A child item","kind":"general","dependencies":[],"verificationCriteria":[]}]}
            """, "\"1\"");
        using var response = await client.SendAsync(decompose);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var childIds = json.RootElement.GetProperty("ids").EnumerateArray().Select(value => value.GetGuid()).ToArray();
        var childId = Assert.Single(childIds);
        Assert.NotEqual(referenceId, childId);

        using var child = await client.GetAsync($"{Root}/{childId}");
        Assert.Equal(HttpStatusCode.OK, child.StatusCode);
    }

    [Fact]
    public async Task UnsafeApiRequests_RequireOneMatchingOriginRegardlessOfClientLabel()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClientWithoutOrigin();

        using var missingWithoutLabel = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: null, includeClientLabel: false);
        using var missingWithoutLabelResponse = await client.SendAsync(missingWithoutLabel);
        await AssertProblemAsync(missingWithoutLabelResponse, HttpStatusCode.BadRequest, "same_origin_required");

        foreach (var clientLabel in new[] { "browser", "agent", "forged" })
        {
            using var missingOrigin = Mutation(
                HttpMethod.Post,
                "/api/missing",
                "{}",
                includeVersion: false,
                origin: null,
                clientLabel: clientLabel);
            using var missingOriginResponse = await client.SendAsync(missingOrigin);
            await AssertProblemAsync(missingOriginResponse, HttpStatusCode.BadRequest, "same_origin_required");
        }

        using var duplicateOrigin = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: null, clientLabel: "agent");
        duplicateOrigin.Headers.TryAddWithoutValidation(
            "Origin",
            new[] { "http://localhost", "http://localhost" });
        using var duplicateOriginResponse = await client.SendAsync(duplicateOrigin);
        await AssertProblemAsync(duplicateOriginResponse, HttpStatusCode.BadRequest, "cross_origin_request");

        using var malformedOrigin = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: "not-an-origin");
        using var malformedOriginResponse = await client.SendAsync(malformedOrigin);
        await AssertProblemAsync(malformedOriginResponse, HttpStatusCode.BadRequest, "cross_origin_request");

        using var nonmatchingOrigin = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: "https://evil.example");
        using var nonmatchingOriginResponse = await client.SendAsync(nonmatchingOrigin);
        await AssertProblemAsync(nonmatchingOriginResponse, HttpStatusCode.BadRequest, "cross_origin_request");

        using var matchingOriginWithoutLabel = Mutation(
            HttpMethod.Post,
            "/api/knowledge/search",
            """{"text":"_baseVersion","mode":"literal","pageSize":10}""",
            includeVersion: false,
            includeClientLabel: false);
        using var matchingOriginResponse = await client.SendAsync(matchingOriginWithoutLabel);
        Assert.Equal(HttpStatusCode.OK, matchingOriginResponse.StatusCode);
    }

    [Fact]
    public async Task Mutations_UseConfiguredAuditAttribution()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreateItemAsync(client);

        using var ready = Mutation(HttpMethod.Post, $"{Root}/{id}/ready", "{}", "\"1\"", clientLabel: "browser");
        using var readyResponse = await client.SendAsync(ready);
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);

        using var scope = factory.Services.CreateScope();
        var auditLog = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        var entries = await auditLog.ReadAllAsync();
        Assert.Equal(2, entries.Count);
        Assert.Equal(Guid.Parse("22222222-2222-4222-8222-222222222222"), entries[0].ActorId!.Value.Value);
        Assert.Equal(Guid.Parse("11111111-1111-4111-8111-111111111111"), entries[1].ActorId!.Value.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("forged")]
    public async Task AuditedMutation_RejectsMissingOrUnsupportedClientLabel(string? clientLabel)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var request = Mutation(
            HttpMethod.Post,
            Root,
            """{"title":"Rejected item","description":"No legacy label","kind":"general"}""",
            includeVersion: false,
            clientLabel: clientLabel ?? string.Empty,
            includeClientLabel: clientLabel is not null);
        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_client");
        using var list = await client.GetAsync(Root);
        using var page = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(0, page.RootElement.GetProperty("totalCount").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task Mutations_RequireJsonContentTypeWithoutClientLabel()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var form = new HttpRequestMessage(HttpMethod.Post, "/api/missing")
        {
            Content = new StringContent("field=value", Encoding.UTF8, "application/x-www-form-urlencoded")
        };
        using var formResponse = await client.SendAsync(form);
        await AssertProblemAsync(formResponse, HttpStatusCode.UnsupportedMediaType, "json_required");
    }

    [Theory]
    [InlineData("ASPNETCORE_URLS", "http://0.0.0.0:5290", "HTTP loopback URLs")]
    [InlineData("Kestrel__Endpoints__External__Url", "http://0.0.0.0:5291", "Kestrel endpoint overrides")]
    public void HostConfiguration_RejectsNonLoopbackListeners(string key, string value, string error)
    {
        var oldValue = System.Environment.GetEnvironmentVariable(key);
        try
        {
            System.Environment.SetEnvironmentVariable(key, value);
            using var factory = new ApiFactory();
            var exception = Record.Exception(() => factory.CreateClient());
            Assert.NotNull(exception);
            Assert.Contains(error, exception.ToString());
        }
        finally
        {
            System.Environment.SetEnvironmentVariable(key, oldValue);
        }
    }

    [Fact]
    public async Task Requests_RejectUntrustedHostsMalformedJsonAndUnknownRoutes()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var untrustedHost = new HttpRequestMessage(HttpMethod.Get, Root);
        untrustedHost.Headers.Host = "rebind.example";
        untrustedHost.Headers.TryAddWithoutValidation("X-Cylon-Client", "agent");
        using var hostResponse = await client.SendAsync(untrustedHost);
        await AssertProblemAsync(hostResponse, HttpStatusCode.BadRequest, "invalid_host");

        using var untrustedMutation = Mutation(
            HttpMethod.Post, "/api/missing", "{}", includeVersion: false, origin: null, clientLabel: "browser");
        untrustedMutation.Headers.Host = "rebind.example";
        using var untrustedMutationResponse = await client.SendAsync(untrustedMutation);
        await AssertProblemAsync(untrustedMutationResponse, HttpStatusCode.BadRequest, "invalid_host");

        using var malformed = Mutation(HttpMethod.Post, Root, "{", includeVersion: false);
        using var malformedResponse = await client.SendAsync(malformed);
        await AssertProblemAsync(malformedResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var missingRoute = await client.GetAsync("/missing");
        await AssertProblemAsync(missingRoute, HttpStatusCode.NotFound, "not_found");

        using var invalidId = await client.GetAsync($"{Root}/not-a-guid");
        await AssertProblemAsync(invalidId, HttpStatusCode.BadRequest, "invalid_request");

        using var missingItem = await client.GetAsync($"{Root}/{Guid.NewGuid()}");
        await AssertProblemAsync(missingItem, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Api_UsesStringOnlyEnumsAndReturnsProblemDetailsForInvalidJson()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var invalidEnum = Mutation(HttpMethod.Post, Root,
            """{"title":"Item","description":"Description","kind":10}""", includeVersion: false);
        using var invalidEnumResponse = await client.SendAsync(invalidEnum);
        await AssertProblemAsync(invalidEnumResponse, HttpStatusCode.BadRequest, "invalid_request");

        using var invalidBody = Mutation(HttpMethod.Post, Root, """{"title":"Item"}""", includeVersion: false);
        using var invalidBodyResponse = await client.SendAsync(invalidBody);
        await AssertProblemAsync(invalidBodyResponse, HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task OpenApi_IsAvailableInProductionAndDescribesErrorsAndPreconditions()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var routes = document.RootElement.GetProperty("paths");
        var create = routes.GetProperty(Root).GetProperty("post");
        var createParameters = create.GetProperty("parameters").EnumerateArray().ToArray();
        var createClient = Assert.Single(createParameters, parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Client"
            && parameter.GetProperty("in").GetString() == "header"
            && parameter.GetProperty("required").GetBoolean());
        Assert.Equal(
            new[] { "browser", "agent" },
            createClient.GetProperty("schema").GetProperty("enum").EnumerateArray()
                .Select(value => value.GetString()).ToArray());
        Assert.DoesNotContain(createParameters, parameter =>
            parameter.GetProperty("name").GetString() == "If-Match");
        var ready = routes.GetProperty($"{Root}/{{id}}/ready").GetProperty("post");
        var parameters = ready.GetProperty("parameters").EnumerateArray().ToArray();
        var ifMatch = Assert.Single(parameters, parameter =>
            parameter.GetProperty("name").GetString() == "If-Match"
            && parameter.GetProperty("in").GetString() == "header"
            && parameter.GetProperty("required").GetBoolean());
        var ifMatchPattern = ifMatch.GetProperty("schema").GetProperty("pattern").GetString()!;
        var matchesIfMatchPattern = new[]
        {
            Regex.IsMatch("\"1\"", ifMatchPattern),
            Regex.IsMatch("\"2147483647\"", ifMatchPattern),
            Regex.IsMatch("\"0\"", ifMatchPattern),
            Regex.IsMatch("\"01\"", ifMatchPattern),
            Regex.IsMatch("\"2147483648\"", ifMatchPattern),
            Regex.IsMatch("\"9999999999999999999999999999999999999999\"", ifMatchPattern),
            Regex.IsMatch("W/\"1\"", ifMatchPattern),
            Regex.IsMatch("*", ifMatchPattern),
            Regex.IsMatch("\"1\", \"2\"", ifMatchPattern)
        };
        Assert.Equal(
            new[] { true, true, false, false, false, false, false, false, false },
            matchesIfMatchPattern);
        var responses = ready.GetProperty("responses");
        Assert.True(responses.TryGetProperty("428", out _));
        Assert.True(responses.TryGetProperty("412", out _));
        Assert.True(responses.TryGetProperty("400", out _));
        var problemSchema = responses.GetProperty("412")
            .GetProperty("content")
            .GetProperty("application/problem+json")
            .GetProperty("schema")
            .GetProperty("$ref")
            .GetString()!;
        var schemaName = problemSchema.Split('/')[^1];
        var problemProperties = document.RootElement.GetProperty("components")
            .GetProperty("schemas")
            .GetProperty(schemaName)
            .GetProperty("properties");
        Assert.True(problemProperties.TryGetProperty("code", out _));
        Assert.True(problemProperties.TryGetProperty("traceId", out _));
        var listParameters = routes.GetProperty(Root).GetProperty("get")
            .GetProperty("parameters").EnumerateArray().ToArray();
        var pageSize = Assert.Single(listParameters, parameter =>
            parameter.GetProperty("name").GetString() == "pageSize");
        Assert.Equal(1, pageSize.GetProperty("schema").GetProperty("minimum").GetInt32());
        Assert.Equal(100, pageSize.GetProperty("schema").GetProperty("maximum").GetInt32());
        var page = Assert.Single(listParameters, parameter =>
            parameter.GetProperty("name").GetString() == "page");
        Assert.Equal(1, page.GetProperty("schema").GetProperty("minimum").GetInt32());
        var status = Assert.Single(listParameters, parameter =>
            parameter.GetProperty("name").GetString() == "status");
        Assert.Contains(
            status.GetProperty("schema").GetProperty("enum").EnumerateArray(),
            value => value.GetString() == "ready");
        Assert.True(routes.TryGetProperty(Root, out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/ready", out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/cancel", out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/dependencies", out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/verification-criteria", out _));
        Assert.True(routes.TryGetProperty($"{Root}/{{id}}/decomposition", out _));
    }

    [Fact]
    public async Task ReopenedHost_RetainsItemsAndAuditEntries()
    {
        var databasePath = Path.Combine(AppContext.BaseDirectory, $"persistent-{Guid.NewGuid():N}.sqlite");
        Guid id;
        try
        {
            using (var firstFactory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false))
            using (var firstClient = firstFactory.CreateClient())
            {
                id = await CreateItemAsync(firstClient);
                using var firstScope = firstFactory.Services.CreateScope();
                var auditLog = firstScope.ServiceProvider.GetRequiredService<IAuditLog>();
                Assert.Single(await auditLog.ReadAllAsync());
            }

            using var reopenedFactory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false);
            using var reopenedClient = reopenedFactory.CreateClient();
            using var read = await reopenedClient.GetAsync($"{Root}/{id}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var reopenedScope = reopenedFactory.Services.CreateScope();
            var reopenedAuditLog = reopenedScope.ServiceProvider.GetRequiredService<IAuditLog>();
            Assert.Single(await reopenedAuditLog.ReadAllAsync());
        }
        finally
        {
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    private static async Task<Guid> CreateItemAsync(HttpClient client, string title = "Item", string kind = "general")
    {
        using var request = Mutation(HttpMethod.Post, Root,
            $$"""{"title":"{{title}}","description":"Description for {{title}}","kind":"{{kind}}"}""",
            includeVersion: false);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static HttpRequestMessage Mutation(
        HttpMethod method,
        string path,
        string body,
        string? ifMatch = null,
        string? origin = "http://localhost",
        bool includeVersion = true,
        string clientLabel = "agent",
        bool includeClientLabel = true)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (includeClientLabel)
            request.Headers.TryAddWithoutValidation("X-Cylon-Client", clientLabel);
        if (origin is not null)
            request.Headers.TryAddWithoutValidation("Origin", origin);
        if (includeVersion && ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static async Task<Guid> ReadResponseIdAsync(HttpResponseMessage response)
    {
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.StartsWith("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(expectedCode, json.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
    }
}
