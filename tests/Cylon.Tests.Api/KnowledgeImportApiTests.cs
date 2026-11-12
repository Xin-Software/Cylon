using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cylon.Application.Knowledge;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;

namespace Cylon.Tests.Api;

public sealed class KnowledgeImportApiTests
{
    [Fact]
    public async Task SubmitReadApplyAndRetry_PreserveExactMarkdownWithoutReadingConfiguredFiles()
    {
        using var factory = new ApiFactory(knowledgePath: "directory-that-does-not-exist");
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();
        const string markdown = "---\r\ntitle: Exact\r\ncustom: {keep: yes}\r\n---\r\n# Original\r\n[missing](other.md#anchor)\r\n";
        var body = Submission(id, markdown);
        using var preview = await Send(client, "/api/knowledge/imports", body);
        Assert.Equal(HttpStatusCode.Created, preview.StatusCode);
        Assert.Equal($"/api/knowledge/imports/{id:D}", preview.Headers.Location?.OriginalString);
        using var previewJson = await JsonDocument.ParseAsync(await preview.Content.ReadAsStreamAsync());
        Assert.Equal("previewed", previewJson.RootElement.GetProperty("status").GetString());
        using var absent = await client.GetAsync("/api/knowledge/documents/by-reference?reference=concept%3Aa");
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        using var read = await client.GetAsync(preview.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using var retry = await Send(client, "/api/knowledge/imports", body);
        Assert.Equal(await preview.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
        using var mismatch = await Send(client, "/api/knowledge/imports", Submission(id, "# Changed"));
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        using var apply = await Send(client, $"/api/knowledge/imports/{id:D}/apply", "{}");
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        using var appliedJson = await JsonDocument.ParseAsync(await apply.Content.ReadAsStreamAsync());
        Assert.Equal("applied", appliedJson.RootElement.GetProperty("status").GetString());
        using var appliedRetry = await Send(client, $"/api/knowledge/imports/{id:D}/apply", "{}");
        Assert.Equal(await apply.Content.ReadAsStringAsync(), await appliedRetry.Content.ReadAsStringAsync());
        using var document = await client.GetAsync("/api/knowledge/documents/by-reference?reference=concept%3Aa");
        using var documentJson = await JsonDocument.ParseAsync(await document.Content.ReadAsStreamAsync());
        Assert.Equal(markdown, documentJson.RootElement.GetProperty("markdown").GetString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"confirm\":true}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"submissionId\":\"not-a-guid\",\"bundleRoot\":\"knowledge\",\"documents\":[]}")]
    public async Task Submit_RejectsLegacyAndMalformedBodies(string body)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var response = await Send(client, "/api/knowledge/imports", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task BodyAndCapacityLimits_UseConfiguredBoundsAndProblemDetails()
    {
        using var factory = new ApiFactory();
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new KnowledgeImportOptions { MaxRequestBytes = 250, MaxPendingBytes = 10 })));
        using var client = configured.CreateClient();
        using var tooLarge = await Send(client, "/api/knowledge/imports", Submission(Guid.NewGuid(), new string('a', 250)));
        Assert.Equal(HttpStatusCode.BadRequest, tooLarge.StatusCode);
        using var first = await Send(client, "/api/knowledge/imports", Submission(Guid.NewGuid(), "1234567890"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        using var capacity = await Send(client, "/api/knowledge/imports", Submission(Guid.NewGuid(), "# A"));
        Assert.Equal(HttpStatusCode.TooManyRequests, capacity.StatusCode);
        Assert.Equal("application/problem+json", capacity.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Lifecycle_ReturnsConflictGoneAndNotFoundWithStoredStatus()
    {
        using var factory = new ApiFactory();
        var clock = new TestClock();
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(clock)));
        using var client = configured.CreateClient();
        var staleId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        using var pending = await Send(client, "/api/knowledge/imports", Submission(staleId, "# Pending"));
        using var other = await Send(client, "/api/knowledge/imports", Submission(otherId, "# Other"));
        using var otherApply = await Send(client, $"/api/knowledge/imports/{otherId:D}/apply", "{}");
        Assert.Equal(HttpStatusCode.OK, otherApply.StatusCode);
        using var stale = await Send(client, $"/api/knowledge/imports/{staleId:D}/apply", "{}");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var status = await client.GetAsync($"/api/knowledge/imports/{staleId:D}");
        Assert.Contains("\"status\":\"stale\"", await status.Content.ReadAsStringAsync());
        var expiredId = Guid.NewGuid();
        using var expiring = await Send(client, "/api/knowledge/imports", Submission(expiredId, "# Expiring"));
        clock.Now = clock.Now.AddHours(25);
        using var expired = await Send(client, $"/api/knowledge/imports/{expiredId:D}/apply", "{}");
        Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);
        using var unknown = await client.GetAsync($"/api/knowledge/imports/{Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var invalidApply = await Send(client, $"/api/knowledge/imports/{otherId:D}/apply", "{\"confirm\":true}");
        Assert.Equal(HttpStatusCode.BadRequest, invalidApply.StatusCode);
    }

    [Fact]
    public async Task BodyLimit_AcceptsExactConfiguredBytesAndRejectsChunkedExcessAndInvalidUtf8()
    {
        using var factory = new ApiFactory();
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new KnowledgeImportOptions { MaxRequestBytes = 250 })));
        using var client = configured.CreateClient();
        var body = Submission(Guid.NewGuid(), "# A").PadRight(250);
        using var boundary = await Send(client, "/api/knowledge/imports", body);
        Assert.Equal(HttpStatusCode.Created, boundary.StatusCode);
        using var overflow = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/imports")
        {
            Content = new UnknownLengthContent(Encoding.UTF8.GetBytes(body + " "))
        };
        using var excessive = await client.SendAsync(overflow);
        Assert.Equal(HttpStatusCode.BadRequest, excessive.StatusCode);
        using var invalid = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/imports")
        {
            Content = new UnknownLengthContent([0xff, 0xfe])
        };
        using var encoding = await client.SendAsync(invalid);
        Assert.Equal(HttpStatusCode.BadRequest, encoding.StatusCode);
        var surrogate = "{\"submissionId\":\"" + Guid.NewGuid()
            + "\",\"bundleRoot\":\"knowledge\",\"documents\":[{\"path\":\"a.md\",\"content\":\"\\ud800\"}]}";
        using var malformedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/knowledge/imports")
        {
            Content = new StringContent(surrogate, Encoding.UTF8, "application/json")
        };
        using var malformedString = await client.SendAsync(malformedRequest);
        Assert.Equal(HttpStatusCode.BadRequest, malformedString.StatusCode);
    }

    [Fact]
    public async Task Configuration_BindsImportLimitsFromTheServerSettings()
    {
        using var factory = new ApiFactory();
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cylon:Knowledge:Imports:MaxDocumentBytes"] = "4",
                ["Cylon:Knowledge:Imports:MaxContentBytes"] = "4",
                ["Cylon:Knowledge:Imports:MaxPendingBytes"] = "4",
                ["Cylon:Knowledge:Imports:PreviewLifetime"] = "00:02:00"
            })));
        using var client = configured.CreateClient();
        using var accepted = await Send(client, "/api/knowledge/imports", Submission(Guid.NewGuid(), "1234"));
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        using var preview = await JsonDocument.ParseAsync(await accepted.Content.ReadAsStreamAsync());
        Assert.Equal(TimeSpan.FromMinutes(2),
            preview.RootElement.GetProperty("expiresAt").GetDateTimeOffset()
            - preview.RootElement.GetProperty("createdAt").GetDateTimeOffset());
        using var excessive = await Send(client, "/api/knowledge/imports", Submission(Guid.NewGuid(), "12345"));
        Assert.Equal(HttpStatusCode.BadRequest, excessive.StatusCode);
        using var capacity = await Send(client, "/api/knowledge/imports", Submission(Guid.NewGuid(), "1234"));
        Assert.Equal(HttpStatusCode.TooManyRequests, capacity.StatusCode);
    }

    [Fact]
    public async Task ImportStatusAndCommittedRetries_SurviveAnApiRestart()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"knowledge-restart-{Guid.NewGuid():N}.sqlite");
        var id = Guid.NewGuid();
        string applied;
        using (var first = new ApiFactory(databasePath: path, deleteDatabaseOnDispose: false))
        using (var client = first.CreateClient())
        {
            using var preview = await Send(client, "/api/knowledge/imports", Submission(id, "# Durable"));
            Assert.Equal(HttpStatusCode.Created, preview.StatusCode);
        }
        using (var restarted = new ApiFactory(databasePath: path, deleteDatabaseOnDispose: false))
        using (var client = restarted.CreateClient())
        {
            using var status = await client.GetAsync($"/api/knowledge/imports/{id:D}");
            Assert.Contains("\"status\":\"previewed\"", await status.Content.ReadAsStringAsync());
            using var apply = await Send(client, $"/api/knowledge/imports/{id:D}/apply", "{}");
            Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
            applied = await apply.Content.ReadAsStringAsync();
        }
        using (var restarted = new ApiFactory(databasePath: path))
        using (var client = restarted.CreateClient())
        {
            using var status = await client.GetAsync($"/api/knowledge/imports/{id:D}");
            Assert.Contains("\"status\":\"applied\"", await status.Content.ReadAsStringAsync());
            using var retry = await Send(client, $"/api/knowledge/imports/{id:D}/apply", "{}");
            Assert.Equal(applied, await retry.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task OpenApi_DescribesImportLifecycleLimitsHeadersAndProblems()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");
        var submit = paths.GetProperty("/api/knowledge/imports").GetProperty("post");
        var description = submit.GetProperty("description").GetString()!;
        foreach (var text in new[] { "16 MiB", "10 MiB", "1 MiB", "1000", "512", "50 MiB", "24 hours", "submissionId", "SHA-256" })
            Assert.Contains(text, description);
        Assert.True(submit.GetProperty("responses").GetProperty("201").GetProperty("headers").TryGetProperty("Location", out _));
        foreach (var code in new[] { "400", "409", "429" })
            Assert.True(submit.GetProperty("responses").GetProperty(code).TryGetProperty("content", out _));
        var apply = paths.GetProperty("/api/knowledge/imports/{submissionId}/apply").GetProperty("post");
        Assert.Contains("committed retry", apply.GetProperty("description").GetString());
        Assert.True(apply.GetProperty("responses").TryGetProperty("410", out _));
        Assert.Single(apply.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "submissionId");
    }

    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly byte[] _bytes;

        public UnknownLengthContent(byte[] bytes)
        {
            _bytes = bytes;
            Headers.ContentType = new("application/json");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static string Submission(Guid id, string markdown) =>
        JsonSerializer.Serialize(new
        {
            submissionId = id,
            bundleRoot = "knowledge",
            documents = new[] { new { path = "a.md", content = markdown } },
            attribution = new { kind = "agent", label = "knowledge import tests" }
        });

    private static async Task<HttpResponseMessage> Send(HttpClient client, string path, string body)
    {
        if (path == "/api/knowledge/imports" || path.EndsWith("/apply", StringComparison.Ordinal))
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject requestBody && requestBody["attribution"] is null)
                {
                    requestBody["attribution"] = JsonSerializer.SerializeToNode(
                        new { kind = "agent", label = "knowledge import tests" });
                    body = requestBody.ToJsonString();
                }
            }
            catch (JsonException)
            {
            }
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        return await client.SendAsync(request);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
