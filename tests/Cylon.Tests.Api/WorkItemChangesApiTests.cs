using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Cylon.Application.Auditing;
using Cylon.Api.WorkItems;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Results;

namespace Cylon.Tests.Api;

public sealed class WorkItemChangesApiTests
{
    private const string ChangesPath = "/api/work-items/changes";
    private const string WorkItemsPath = "/api/work-items";

    [Fact]
    public async Task Changes_PublishesCommittedPlanChanges()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, ChangesPath);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        Assert.Equal("heartbeat", (await ReadEventAsync(reader, timeout.Token)).Name);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/plans")
        { Content = JsonContent.Create(new { title = "Live plan", body = "", attribution = new { kind = "agent" } }) };
        create.Headers.Add("Origin", client.BaseAddress!.ToString().TrimEnd('/'));
        using var created = await client.SendAsync(create, timeout.Token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync(timeout.Token));
        var change = await ReadEventAsync(reader, timeout.Token);
        Assert.Equal("plan-change", change.Name);
        using var data = JsonDocument.Parse(change.Data);
        Assert.Equal(json.RootElement.GetProperty("id").GetGuid(), data.RootElement.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Changes_FlushesHeartbeatBeforeClientDisconnects()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, ChangesPath);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var heartbeat = await ReadEventAsync(reader, timeout.Token);

        Assert.Equal("heartbeat", heartbeat.Name);
    }

    [Fact]
    public async Task Changes_PublishesCommittedWorkItemIdAndVersion()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, ChangesPath);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        Assert.Equal("heartbeat", (await ReadEventAsync(reader, timeout.Token)).Name);

        using var create = CreateWorkItemRequest("Committed item");
        using var created = await client.SendAsync(create, timeout.Token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdBody = await JsonDocument.ParseAsync(
            await created.Content.ReadAsStreamAsync(timeout.Token),
            cancellationToken: timeout.Token);
        var id = createdBody.RootElement.GetProperty("id").GetGuid();

        var change = await ReadEventAsync(reader, timeout.Token);
        Assert.Equal("work-item-change", change.Name);
        using var data = JsonDocument.Parse(change.Data);
        Assert.Equal(id, data.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(1, data.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Changes_StreamsOnlyTheSelectedProject()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var client = factory.CreateClient();
        async Task<Guid> Project(string name)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
            { Content = JsonContent.Create(new { name, attribution = new { kind = "agent" } }) };
            request.Headers.Add("Origin", client.BaseAddress!.ToString().TrimEnd('/'));
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("id").GetGuid();
        }
        var first = await Project("First");
        var second = await Project("Second");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        async Task<(HttpResponseMessage Response, StreamReader Reader)> Open(Guid project)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ChangesPath);
            request.Headers.Add("X-Cylon-Project", project.ToString());
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
            Assert.Equal("heartbeat", (await ReadEventAsync(reader, timeout.Token)).Name);
            return (response, reader);
        }
        var a = await Open(first);
        var b = await Open(second);
        using var aResponse = a.Response;
        using var bResponse = b.Response;
        using var aReader = a.Reader;
        using var bReader = b.Reader;
        async Task<Guid> Create(Guid project)
        {
            using var request = CreateWorkItemRequest("Project item");
            request.Headers.Add("X-Cylon-Project", project.ToString());
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return json.RootElement.GetProperty("id").GetGuid();
        }
        var firstId = await Create(first);
        var secondId = await Create(second);
        using var firstEvent = JsonDocument.Parse((await ReadEventAsync(aReader, timeout.Token)).Data);
        using var secondEvent = JsonDocument.Parse((await ReadEventAsync(bReader, timeout.Token)).Data);
        Assert.Equal(firstId, firstEvent.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(secondId, secondEvent.RootElement.GetProperty("id").GetGuid());
        var nextFirstId = await Create(first);
        using var nextFirstEvent = JsonDocument.Parse((await ReadEventAsync(aReader, timeout.Token)).Data);
        Assert.Equal(nextFirstId, nextFirstEvent.RootElement.GetProperty("id").GetGuid());

        async Task<Guid> CreatePlan(Guid project)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/plans")
            { Content = JsonContent.Create(new { title = "Project plan", body = "", attribution = new { kind = "agent" } }) };
            request.Headers.Add("Origin", client.BaseAddress!.ToString().TrimEnd('/'));
            request.Headers.Add("X-Cylon-Project", project.ToString());
            using var response = await client.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return json.RootElement.GetProperty("id").GetGuid();
        }
        var firstPlanId = await CreatePlan(first);
        var secondPlanId = await CreatePlan(second);
        var firstPlanEvent = await ReadEventAsync(aReader, timeout.Token);
        var secondPlanEvent = await ReadEventAsync(bReader, timeout.Token);
        Assert.Equal("plan-change", firstPlanEvent.Name);
        Assert.Equal("plan-change", secondPlanEvent.Name);
        using var firstPlan = JsonDocument.Parse(firstPlanEvent.Data);
        using var secondPlan = JsonDocument.Parse(secondPlanEvent.Data);
        Assert.Equal(firstPlanId, firstPlan.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(secondPlanId, secondPlan.RootElement.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Changes_SendsResetWhenSubscriberBufferOverflows()
    {
        var broadcaster = new WorkItemChangesBroadcaster();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var stream = WorkItemChangesEndpoint.StreamAsync(broadcaster, timeout.Token)
            .GetAsyncEnumerator();

        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("heartbeat", stream.Current.EventType);

        for (var version = 1; version <= WorkItemChangesBroadcaster.SubscriberCapacity + 1; version++)
            broadcaster.Publish(new WorkItemChangeNotification(Guid.NewGuid(), version));

        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(timeout.Token));
        Assert.Equal("work-item-reset", stream.Current.EventType);
        Assert.Null(stream.Current.Data.Id);
        Assert.Null(stream.Current.Data.Version);

        for (var index = 0; index < WorkItemChangesBroadcaster.SubscriberCapacity; index++)
        {
            Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(timeout.Token));
            Assert.Equal("work-item-change", stream.Current.EventType);
        }
    }

    [Fact]
    public async Task Changes_DoesNotPublishWorkItemChangesFromRolledBackCommands()
    {
        var auditLog = new SwitchableAuditLog();
        using var factory = new ApiFactory();
        using var configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IAuditLog>(auditLog)));
        using var client = configured.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, ChangesPath);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        Assert.Equal("heartbeat", (await ReadEventAsync(reader, timeout.Token)).Name);

        using var failedCreate = CreateWorkItemRequest("Rolled back item");
        using var failed = await client.SendAsync(failedCreate, timeout.Token);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        using var emptyList = await client.GetAsync(WorkItemsPath, timeout.Token);
        using var emptyBody = await JsonDocument.ParseAsync(
            await emptyList.Content.ReadAsStreamAsync(timeout.Token),
            cancellationToken: timeout.Token);
        Assert.Equal(0, emptyBody.RootElement.GetProperty("totalCount").GetInt32());

        auditLog.FailWrites = false;
        using var successfulCreate = CreateWorkItemRequest("Committed item");
        using var successful = await client.SendAsync(successfulCreate, timeout.Token);
        Assert.Equal(HttpStatusCode.Created, successful.StatusCode);
        using var successfulBody = await JsonDocument.ParseAsync(
            await successful.Content.ReadAsStreamAsync(timeout.Token),
            cancellationToken: timeout.Token);
        var id = successfulBody.RootElement.GetProperty("id").GetGuid();

        var change = await ReadEventAsync(reader, timeout.Token);
        Assert.Equal("work-item-change", change.Name);
        using var data = JsonDocument.Parse(change.Data);
        Assert.Equal(id, data.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(1, data.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Changes_RejectsInvalidHost()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, ChangesPath);
        request.Headers.Host = "outside.example";

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal("invalid_host", problem.RootElement.GetProperty("code").GetString());
    }

    private static HttpRequestMessage CreateWorkItemRequest(string title) =>
        new(HttpMethod.Post, WorkItemsPath)
        {
            Content = JsonContent.Create(new
            {
                title,
                description = "A work item change notification test.",
                kind = "general",
                difficulty = "low",
                attribution = new { kind = "agent" }
            })
        };

    private static async Task<(string Name, string Data)> ReadEventAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        string? name = null;
        var data = new StringBuilder();

        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken)
                ?? throw new EndOfStreamException("The event stream ended before an event arrived.");
            if (line.Length == 0)
            {
                if (name is not null || data.Length > 0)
                    return (name ?? "message", data.ToString());

                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
                name = line["event:".Length..].Trim();
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0)
                    data.Append('\n');
                data.Append(line["data:".Length..].TrimStart());
            }
        }
    }

    private sealed class SwitchableAuditLog : IAuditLog
    {
        public bool FailWrites { get; set; } = true;

        public Task<Result<Unit>> AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default) =>
            Task.FromResult(FailWrites
                ? new Error("Audit failure.").ToFailureResult<Unit>()
                : Result<Unit>.Success(Unit.Value));

        public Task<IReadOnlyList<AuditEntry>> ReadAsync(
            Guid aggregateId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);

        public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);
    }
}
