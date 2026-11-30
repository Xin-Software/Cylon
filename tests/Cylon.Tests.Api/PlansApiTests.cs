using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text;
using Cylon.Application.Auditing;
using Cylon.Api.Plans;
using Cylon.Application.Contracts.Plans;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Api;

public sealed class PlansApiTests
{
    private const string Root = "/api/plans";

    [Fact]
    public void PlanResponse_IncludesAgreementAttributionWithTheContractShape()
    {
        var agreedAt = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var attribution = new Cylon.Application.Contracts.CallerAttribution(
            Cylon.Application.Contracts.AttributionKind.Agent,
            "copilot",
            Cylon.Application.Contracts.AttributionSource.Caller);
        var plan = new Cylon.Application.Contracts.Plans.PlanReadModel(
            Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
            "Plan",
            "Body",
            [],
            Cylon.Application.Contracts.Plans.PlanStatus.Agreed,
            2,
            1,
            1,
            null,
            agreedAt,
            agreedAt.AddMinutes(-1),
            agreedAt,
            attribution);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));

        var json = JsonSerializer.SerializeToElement(PlanApiResponse.From(plan), options);
        var agreementAttribution = json.GetProperty("agreementAttribution");

        Assert.Equal(3, agreementAttribution.EnumerateObject().Count());
        Assert.Equal("agent", agreementAttribution.GetProperty("kind").GetString());
        Assert.Equal("copilot", agreementAttribution.GetProperty("label").GetString());
        Assert.Equal("caller", agreementAttribution.GetProperty("source").GetString());
    }

    [Fact]
    public void PlanResponse_PreservesHistoricalActorIdAndMarksUnknownLegacyAttribution()
    {
        var historicalActor = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
        var agreedAt = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var attribution = new Cylon.Application.Contracts.CallerAttribution(
            Cylon.Application.Contracts.AttributionKind.Unknown,
            null,
            Cylon.Application.Contracts.AttributionSource.Legacy);
        var plan = new Cylon.Application.Contracts.Plans.PlanReadModel(
            Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),
            "Plan",
            "Body",
            [],
            Cylon.Application.Contracts.Plans.PlanStatus.Agreed,
            2,
            1,
            1,
            historicalActor,
            agreedAt,
            agreedAt.AddMinutes(-1),
            agreedAt,
            attribution);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));

        var json = JsonSerializer.SerializeToElement(PlanApiResponse.From(plan), options);

        Assert.Equal(historicalActor, json.GetProperty("agreedBy").GetGuid());
        var agreementAttribution = json.GetProperty("agreementAttribution");
        Assert.Equal("unknown", agreementAttribution.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, agreementAttribution.GetProperty("label").ValueKind);
        Assert.Equal("legacy", agreementAttribution.GetProperty("source").GetString());
    }

    [Fact]
    public async Task CreateAndRead_ReturnsPlanAndVersion()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/plans")
        {
            Content = JsonContent.Create(new
            {
                title = "Plan",
                body = "Body",
                attribution = new { kind = "agent", label = "api test" }
            })
        };
        request.Headers.Add("Origin", "http://localhost");

        using var created = await client.SendAsync(request);

        Assert.True(created.StatusCode == HttpStatusCode.Created,
            $"Expected plan creation, received {(int)created.StatusCode}: {await created.Content.ReadAsStringAsync()}");
        using var createdJson = await JsonDocument.ParseAsync(await created.Content.ReadAsStreamAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();
        Assert.Equal($"{Root}/{id}", created.Headers.Location?.OriginalString);
        using var read = await client.GetAsync($"/api/plans/{id}");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("\"1\"", read.Headers.ETag?.Tag);
        using var plan = await JsonDocument.ParseAsync(await read.Content.ReadAsStreamAsync());
        Assert.Equal("Plan", plan.RootElement.GetProperty("title").GetString());
        Assert.Equal("Body", plan.RootElement.GetProperty("body").GetString());
        Assert.Equal("draft", plan.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Create_RejectsMissingOrInvalidAttributionWithoutCreatingAPlanOrAudit()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var invalidBodies = new[]
        {
            """{"title":"Plan","body":"Body"}""",
            """{"title":"Plan","body":"Body","attribution":null}""",
            """{"title":"Plan","body":"Body","attribution":{"kind":null}}""",
            """{"title":"Plan","body":"Body","attribution":{"kind":"other"}}""",
            """{"title":"Plan","body":"Body","attribution":{"kind":"human","label":" "}}"""
        };

        foreach (var body in invalidBodies)
        {
            using var request = MutationWithoutClientHeader(HttpMethod.Post, Root, body);
            using var response = await client.SendAsync(request);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_attribution");
        }

        using var list = await client.GetAsync(Root);
        using var listJson = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(0, listJson.RootElement.GetProperty("totalCount").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task Create_RejectsEveryObsoleteActorFieldWithoutCreatingAPlan()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var obsoleteFields = new[] { "actorId", "executorId", "reviewerId", "agreedBy", "ActorId" };

        foreach (var field in obsoleteFields)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["title"] = "Plan",
                ["body"] = "Body",
                [field] = "33333333-3333-4333-8333-333333333333",
                ["attribution"] = new { kind = "human" }
            });
            using var request = MutationWithoutClientHeader(HttpMethod.Post, Root, body);
            using var response = await client.SendAsync(request);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");
        }

        using var list = await client.GetAsync(Root);
        using var listJson = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
        Assert.Equal(0, listJson.RootElement.GetProperty("totalCount").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task CreateAndPlanDecisions_AcceptHumanAndAgentClaimsWithoutClientHeadersOrActors()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var humanPlanId = await CreatePlanThroughLegacyCommandAsync(factory);
        using (var agree = MutationWithoutClientHeader(HttpMethod.Post, $"{Root}/{humanPlanId}/agreement",
                   """{"expectedRevision":1,"attribution":{"kind":"human","label":"decision caller"}}""", "\"1\""))
        using (var agreeResponse = await client.SendAsync(agree))
            Assert.Equal(HttpStatusCode.OK, agreeResponse.StatusCode);

        using var agreed = await ReadPlanAsync(client, humanPlanId);
        var humanAttribution = agreed.RootElement.GetProperty("agreementAttribution");
        Assert.Equal("human", humanAttribution.GetProperty("kind").GetString());
        Assert.Equal("decision caller", humanAttribution.GetProperty("label").GetString());
        Assert.Equal("caller", humanAttribution.GetProperty("source").GetString());
        Assert.True(agreed.RootElement.GetProperty("agreedBy").ValueKind is JsonValueKind.Null);

        using (var withdraw = MutationWithoutClientHeader(HttpMethod.Post, $"{Root}/{humanPlanId}/withdrawal",
                   """{"expectedRevision":1,"attribution":{"kind":"agent","label":"review agent"}}""", "\"2\""))
        using (var withdrawResponse = await client.SendAsync(withdraw))
            Assert.Equal(HttpStatusCode.OK, withdrawResponse.StatusCode);
        using var withdrawn = await ReadPlanAsync(client, humanPlanId);
        Assert.Equal(JsonValueKind.Null, withdrawn.RootElement.GetProperty("agreementAttribution").ValueKind);

        var agentPlanId = await CreatePlanThroughLegacyCommandAsync(factory);
        using (var agree = MutationWithoutClientHeader(HttpMethod.Post, $"{Root}/{agentPlanId}/agreement",
                   """{"expectedRevision":1,"attribution":{"kind":"agent","label":"quality agent"}}""", "\"1\""))
        using (var agreeResponse = await client.SendAsync(agree))
            Assert.Equal(HttpStatusCode.OK, agreeResponse.StatusCode);

        using (var withdraw = MutationWithoutClientHeader(HttpMethod.Post, $"{Root}/{agentPlanId}/withdrawal",
                   """{"expectedRevision":1,"attribution":{"kind":"human","label":"decision caller"}}""", "\"2\""))
        using (var withdrawResponse = await client.SendAsync(withdraw))
            Assert.Equal(HttpStatusCode.OK, withdrawResponse.StatusCode);
    }

    [Fact]
    public async Task EveryPlanMutation_RejectsMissingAttributionWithoutChangingStateOrWritingAudit()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanThroughLegacyCommandAsync(factory);
        var itemId = Guid.NewGuid();
        var cases = new (HttpMethod Method, string Path, string Body)[]
        {
            (HttpMethod.Put, $"{Root}/{id}/title", """{"title":"Updated","expectedRevision":1}"""),
            (HttpMethod.Put, $"{Root}/{id}/body", """{"body":"Updated","expectedRevision":1}"""),
            (HttpMethod.Post, $"{Root}/{id}/checklist", """{"text":"Item","expectedRevision":1}"""),
            (HttpMethod.Put, $"{Root}/{id}/checklist/{itemId}", """{"text":"Edited","expectedRevision":1}"""),
            (HttpMethod.Delete, $"{Root}/{id}/checklist/{itemId}", """{"expectedRevision":1}"""),
            (HttpMethod.Put, $"{Root}/{id}/checklist/order", """{"itemIds":[],"expectedRevision":1}"""),
            (HttpMethod.Put, $"{Root}/{id}/checklist/{itemId}/checked", """{"isChecked":true,"expectedRevision":1}"""),
            (HttpMethod.Post, $"{Root}/{id}/agreement", """{"expectedRevision":1}"""),
            (HttpMethod.Post, $"{Root}/{id}/withdrawal", """{"expectedRevision":1}"""),
            (HttpMethod.Post, $"{Root}/{id}/close", """{"expectedRevision":1}"""),
            (HttpMethod.Post, $"{Root}/{id}/abandon", """{"expectedRevision":1}""")
        };

        foreach (var (method, path, body) in cases)
        {
            using var request = MutationWithoutClientHeader(method, path, body, "\"1\"");
            using var response = await client.SendAsync(request);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_attribution");

            var invalidAttribution = JsonNode.Parse(body)!.AsObject();
            invalidAttribution["attribution"] = new JsonObject { ["kind"] = "Human" };
            using var invalidRequest = MutationWithoutClientHeader(method, path, invalidAttribution.ToJsonString(), "\"1\"");
            using var invalidResponse = await client.SendAsync(invalidRequest);
            await AssertProblemAsync(invalidResponse, HttpStatusCode.BadRequest, "invalid_attribution");

            var obsoleteActor = JsonNode.Parse(body)!.AsObject();
            obsoleteActor["attribution"] = new JsonObject { ["kind"] = "agent" };
            obsoleteActor["executorId"] = "33333333-3333-4333-8333-333333333333";
            using var obsoleteRequest = MutationWithoutClientHeader(method, path, obsoleteActor.ToJsonString(), "\"1\"");
            using var obsoleteResponse = await client.SendAsync(obsoleteRequest);
            await AssertProblemAsync(obsoleteResponse, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");
        }

        using var plan = await ReadPlanAsync(client, id);
        Assert.Equal("draft", plan.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, plan.RootElement.GetProperty("version").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task PlanMutation_RejectsLegacyActorFieldsBeforeApplyingTheMutation()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanThroughLegacyCommandAsync(factory);
        using var request = MutationWithoutClientHeader(HttpMethod.Put, $"{Root}/{id}/title",
            """{"title":"Updated","expectedRevision":1,"actorId":"33333333-3333-4333-8333-333333333333","attribution":{"kind":"agent"}}""",
            "\"1\"");

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "legacy_attribution_not_supported");
        using var plan = await ReadPlanAsync(client, id);
        Assert.Equal("Plan", plan.RootElement.GetProperty("title").GetString());
        Assert.Equal(1, plan.RootElement.GetProperty("version").GetInt32());
        using var scope = factory.Services.CreateScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task Mutations_RequireVersionsAndRevisions_AndApplyEveryPlanOperation()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanAsync(client);

        using (var missing = Mutation(HttpMethod.Put, $"{Root}/{id}/title", """{"title":"Updated","expectedRevision":1}"""))
        using (var missingResponse = await client.SendAsync(missing))
            await AssertProblemAsync(missingResponse, HttpStatusCode.PreconditionRequired, "precondition_required");

        using (var malformed = Mutation(HttpMethod.Put, $"{Root}/{id}/title", """{"title":"Updated","expectedRevision":1}""", "1"))
        using (var malformedResponse = await client.SendAsync(malformed))
            await AssertProblemAsync(malformedResponse, HttpStatusCode.BadRequest, "invalid_precondition");

        using (var missingRevision = Mutation(HttpMethod.Put, $"{Root}/{id}/title",
                   """{"title":"Updated","attribution":{"kind":"human"}}""", "\"1\""))
        using (var missingRevisionResponse = await client.SendAsync(missingRevision))
            await AssertProblemAsync(missingRevisionResponse, HttpStatusCode.BadRequest, "invalid_request");

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/title",
            """{"title":"Updated","expectedRevision":1,"attribution":{"kind":"human"}}""", 1);
        using (var staleRevision = Mutation(HttpMethod.Put, $"{Root}/{id}/body",
                   """{"body":"Stale body","expectedRevision":1,"attribution":{"kind":"agent"}}""", "\"2\""))
        using (var staleRevisionResponse = await client.SendAsync(staleRevision))
            await AssertProblemAsync(staleRevisionResponse, HttpStatusCode.BadRequest, "invalid_request");

        using (var stale = Mutation(HttpMethod.Put, $"{Root}/{id}/body",
                   """{"body":"New body","expectedRevision":2,"attribution":{"kind":"human"}}""", "\"1\""))
        using (var staleResponse = await client.SendAsync(stale))
            await AssertProblemAsync(staleResponse, HttpStatusCode.PreconditionFailed, "stale_version");

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/body",
            """{"body":"New body","expectedRevision":2,"attribution":{"kind":"agent","label":"test agent"}}""", 2);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"First","expectedRevision":3,"attribution":{"kind":"human"}}""", 3);
        var checklist = await ReadPlanAsync(client, id);
        var firstItemId = checklist.RootElement.GetProperty("checklist")[0].GetProperty("id").GetGuid();

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{firstItemId}/checked",
            """{"isChecked":true,"expectedRevision":4,"attribution":{"kind":"human"}}""", 4);
        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{firstItemId}",
            """{"text":"First edited","expectedRevision":4,"attribution":{"kind":"human"}}""", 5);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"Second","expectedRevision":5,"attribution":{"kind":"agent"}}""", 6);
        checklist = await ReadPlanAsync(client, id);
        var itemIds = checklist.RootElement.GetProperty("checklist").EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).ToArray();
        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/order",
            JsonSerializer.Serialize(new { itemIds = itemIds.Reverse().ToArray(), expectedRevision = 6,
                attribution = new { kind = "agent" } }), 7);
        await SendMutationAsync(client, HttpMethod.Delete, $"{Root}/{id}/checklist/{firstItemId}",
            """{"expectedRevision":7,"attribution":{"kind":"human"}}""", 8);

        using (var agree = Mutation(HttpMethod.Post, $"{Root}/{id}/agreement",
                   """{"expectedRevision":8,"attribution":{"kind":"human","label":"decision caller"}}""", "\"9\""))
        using (var agreeResponse = await client.SendAsync(agree))
            Assert.Equal(HttpStatusCode.OK, agreeResponse.StatusCode);

        var agreed = await ReadPlanAsync(client, id);
        Assert.Equal("agreed", agreed.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, agreed.RootElement.GetProperty("agreedBy").ValueKind);
        Assert.Equal(8, agreed.RootElement.GetProperty("agreedRevision").GetInt32());
        Assert.Equal("human", agreed.RootElement.GetProperty("agreementAttribution").GetProperty("kind").GetString());

        using (var withdrawal = Mutation(HttpMethod.Post, $"{Root}/{id}/withdrawal",
                   """{"expectedRevision":8,"attribution":{"kind":"agent","label":"withdrawal caller"}}""", "\"10\""))
        using (var withdrawalResponse = await client.SendAsync(withdrawal))
            Assert.Equal(HttpStatusCode.OK, withdrawalResponse.StatusCode);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/close",
            """{"expectedRevision":8,"attribution":{"kind":"agent"}}""", 11);

        var closed = await ReadPlanAsync(client, id);
        Assert.Equal("closed", closed.RootElement.GetProperty("status").GetString());
        Assert.Equal(12, closed.RootElement.GetProperty("version").GetInt32());

        using var secondPlanFactory = new ApiFactory();
        using var secondClient = secondPlanFactory.CreateClient();
        var secondId = await CreatePlanAsync(secondClient);
        await SendMutationAsync(secondClient, HttpMethod.Post, $"{Root}/{secondId}/abandon",
            """{"expectedRevision":1,"attribution":{"kind":"human"}}""", 1);
        var abandoned = await ReadPlanAsync(secondClient, secondId);
        Assert.Equal("abandoned", abandoned.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task ChecklistProgress_ChangesVersionAndAuditWithoutChangingRevisionOrAgreement()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanAsync(client);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"First","expectedRevision":1,"attribution":{"kind":"agent"}}""", 1);
        using var checklist = await ReadPlanAsync(client, id);
        var itemId = checklist.RootElement.GetProperty("checklist")[0].GetProperty("id").GetGuid();
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/agreement",
            """{"expectedRevision":2,"attribution":{"kind":"agent","label":"approver"}}""", 2);

        using var agreed = await ReadPlanAsync(client, id);
        var agreedAt = agreed.RootElement.GetProperty("agreedAt").GetDateTimeOffset();
        var agreementAttribution = agreed.RootElement.GetProperty("agreementAttribution").Clone();

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{itemId}/checked",
            """{"isChecked":true,"expectedRevision":2,"attribution":{"kind":"agent"}}""", 3);

        using var checkedPlan = await ReadPlanAsync(client, id);
        Assert.True(checkedPlan.RootElement.GetProperty("checklist")[0].GetProperty("isChecked").GetBoolean());
        Assert.Equal(4, checkedPlan.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(2, checkedPlan.RootElement.GetProperty("revision").GetInt32());
        Assert.Equal("agreed", checkedPlan.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, checkedPlan.RootElement.GetProperty("agreedRevision").GetInt32());
        Assert.Equal(JsonValueKind.Null, checkedPlan.RootElement.GetProperty("agreedBy").ValueKind);
        Assert.Equal(agreedAt, checkedPlan.RootElement.GetProperty("agreedAt").GetDateTimeOffset());
        Assert.Equal(agreementAttribution.GetRawText(),
            checkedPlan.RootElement.GetProperty("agreementAttribution").GetRawText());

        var checkedAudit = await ReadAuditAsync(factory, id);
        Assert.Equal(4, checkedAudit.Count);
        Assert.Equal(4, checkedAudit[^1].AggregateVersion);
        Assert.Equal("Cylon.Domain.Plans.PlanChecklistItemCheckChanged", checkedAudit[^1].EventType);

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{itemId}/checked",
            """{"isChecked":false,"expectedRevision":2,"attribution":{"kind":"agent"}}""", 4);

        using var uncheckedPlan = await ReadPlanAsync(client, id);
        Assert.False(uncheckedPlan.RootElement.GetProperty("checklist")[0].GetProperty("isChecked").GetBoolean());
        Assert.Equal(5, uncheckedPlan.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(2, uncheckedPlan.RootElement.GetProperty("revision").GetInt32());
        Assert.Equal("agreed", uncheckedPlan.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, uncheckedPlan.RootElement.GetProperty("agreedRevision").GetInt32());
        Assert.Equal(JsonValueKind.Null, uncheckedPlan.RootElement.GetProperty("agreedBy").ValueKind);
        Assert.Equal(agreedAt, uncheckedPlan.RootElement.GetProperty("agreedAt").GetDateTimeOffset());
        Assert.Equal(agreementAttribution.GetRawText(),
            uncheckedPlan.RootElement.GetProperty("agreementAttribution").GetRawText());

        var uncheckedAudit = await ReadAuditAsync(factory, id);
        Assert.Equal(5, uncheckedAudit.Count);
        Assert.Equal(5, uncheckedAudit[^1].AggregateVersion);
        Assert.Equal("Cylon.Domain.Plans.PlanChecklistItemCheckChanged", uncheckedAudit[^1].EventType);
    }

    [Fact]
    public async Task ChecklistProgressNoOp_PreservesCountersAndAuditAndRejectsStaleVersion()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanAsync(client);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"First","expectedRevision":1,"attribution":{"kind":"agent"}}""", 1);
        using var checklist = await ReadPlanAsync(client, id);
        var itemId = checklist.RootElement.GetProperty("checklist")[0].GetProperty("id").GetGuid();
        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{itemId}/checked",
            """{"isChecked":true,"expectedRevision":2,"attribution":{"kind":"agent"}}""", 2);
        using var changedPlan = await ReadPlanAsync(client, id);
        var changedAt = changedPlan.RootElement.GetProperty("updatedAt").GetDateTimeOffset();

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{itemId}/checked",
            """{"isChecked":true,"expectedRevision":2,"attribution":{"kind":"agent"}}""", 3);

        using var noOpPlan = await ReadPlanAsync(client, id);
        Assert.Equal(3, noOpPlan.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(2, noOpPlan.RootElement.GetProperty("revision").GetInt32());
        Assert.Equal(changedAt, noOpPlan.RootElement.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(3, (await ReadAuditAsync(factory, id)).Count);

        using var stale = Mutation(HttpMethod.Put, $"{Root}/{id}/checklist/{itemId}/checked",
            """{"isChecked":false,"expectedRevision":2,"attribution":{"kind":"agent"}}""", "\"2\"");
        using var staleResponse = await client.SendAsync(stale);

        await AssertProblemAsync(staleResponse, HttpStatusCode.PreconditionFailed, "stale_version");
        using var unchanged = await ReadPlanAsync(client, id);
        Assert.True(unchanged.RootElement.GetProperty("checklist")[0].GetProperty("isChecked").GetBoolean());
        Assert.Equal(3, unchanged.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(2, unchanged.RootElement.GetProperty("revision").GetInt32());
        Assert.Equal(3, (await ReadAuditAsync(factory, id)).Count);
    }

    [Fact]
    public async Task ContentChanges_AfterAgreementAdvanceRevisionAndPreserveAgreementHistory()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanAsync(client);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"First","expectedRevision":1,"attribution":{"kind":"agent"}}""", 1);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"Second","expectedRevision":2,"attribution":{"kind":"agent"}}""", 2);
        using var checklist = await ReadPlanAsync(client, id);
        var initialItems = checklist.RootElement.GetProperty("checklist").EnumerateArray().ToArray();
        var firstItemId = initialItems[0].GetProperty("id").GetGuid();
        var secondItemId = initialItems[1].GetProperty("id").GetGuid();
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/agreement",
            """{"expectedRevision":3,"attribution":{"kind":"agent","label":"approver"}}""", 3);

        using var agreed = await ReadPlanAsync(client, id);
        var agreedAt = agreed.RootElement.GetProperty("agreedAt").GetDateTimeOffset();
        var agreementAttribution = agreed.RootElement.GetProperty("agreementAttribution").Clone();

        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/title",
            """{"title":"Updated title","expectedRevision":3,"attribution":{"kind":"agent"}}""", 4);
        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/body",
            """{"body":"Updated body","expectedRevision":4,"attribution":{"kind":"agent"}}""", 5);
        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/{firstItemId}",
            """{"text":"Edited first","expectedRevision":5,"attribution":{"kind":"agent"}}""", 6);
        await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{id}/checklist",
            """{"text":"Third","expectedRevision":6,"attribution":{"kind":"agent"}}""", 7);
        using var extendedChecklist = await ReadPlanAsync(client, id);
        var extendedItems = extendedChecklist.RootElement.GetProperty("checklist").EnumerateArray().ToArray();
        var thirdItemId = extendedItems[2].GetProperty("id").GetGuid();
        await SendMutationAsync(client, HttpMethod.Put, $"{Root}/{id}/checklist/order",
            JsonSerializer.Serialize(new
            {
                itemIds = new[] { secondItemId, thirdItemId, firstItemId },
                expectedRevision = 7,
                attribution = new { kind = "agent" }
            }), 8);
        await SendMutationAsync(client, HttpMethod.Delete, $"{Root}/{id}/checklist/{secondItemId}",
            """{"expectedRevision":8,"attribution":{"kind":"agent"}}""", 9);

        using var changed = await ReadPlanAsync(client, id);
        Assert.Equal("Updated title", changed.RootElement.GetProperty("title").GetString());
        Assert.Equal("Updated body", changed.RootElement.GetProperty("body").GetString());
        Assert.Equal(10, changed.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(9, changed.RootElement.GetProperty("revision").GetInt32());
        Assert.Equal(3, changed.RootElement.GetProperty("agreedRevision").GetInt32());
        Assert.Equal(JsonValueKind.Null, changed.RootElement.GetProperty("agreedBy").ValueKind);
        Assert.Equal(agreedAt, changed.RootElement.GetProperty("agreedAt").GetDateTimeOffset());
        Assert.Equal(agreementAttribution.GetRawText(),
            changed.RootElement.GetProperty("agreementAttribution").GetRawText());
        Assert.Equal("agreed", changed.RootElement.GetProperty("status").GetString());
        Assert.Equal(new[] { thirdItemId, firstItemId },
            changed.RootElement.GetProperty("checklist").EnumerateArray()
                .Select(item => item.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task List_ValidatesPagingAndPersistsAcrossHostRestart()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"plans-{Guid.NewGuid():N}.sqlite");
        Guid id;
        using (var factory = new ApiFactory(path, deleteDatabaseOnDispose: false))
        using (var client = factory.CreateClient())
        {
            id = await CreatePlanAsync(client);
            var abandonedId = await CreatePlanAsync(client);
            await SendMutationAsync(client, HttpMethod.Post, $"{Root}/{abandonedId}/abandon",
                """{"expectedRevision":1,"attribution":{"kind":"human"}}""", 1);
            using var invalidPage = await client.GetAsync($"{Root}?page=0");
            await AssertProblemAsync(invalidPage, HttpStatusCode.BadRequest, "invalid_request");
            using var invalidStatus = await client.GetAsync($"{Root}?status=invalid");
            await AssertProblemAsync(invalidStatus, HttpStatusCode.BadRequest, "invalid_request");
            using var repeatedPage = await client.GetAsync($"{Root}?page=1&page=2");
            await AssertProblemAsync(repeatedPage, HttpStatusCode.BadRequest, "invalid_request");
            using var filtered = await client.GetAsync($"{Root}?status=abandoned");
            using var filteredJson = await JsonDocument.ParseAsync(await filtered.Content.ReadAsStreamAsync());
            Assert.Equal(1, filteredJson.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Equal(abandonedId, filteredJson.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid());
        }

        using (var reopened = new ApiFactory(path))
        using (var client = reopened.CreateClient())
        {
            using var read = await client.GetAsync($"{Root}/{id}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var list = await client.GetAsync($"{Root}?page=1&pageSize=1");
            using var listJson = await JsonDocument.ParseAsync(await list.Content.ReadAsStreamAsync());
            Assert.Equal(2, listJson.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Equal(2, listJson.RootElement.GetProperty("totalPages").GetInt32());
            Assert.Equal(1, listJson.RootElement.GetProperty("items").GetArrayLength());
        }
    }

    [Fact]
    public async Task ConcurrentLifecycleMutations_AllowOnlyOneAggregateVersionCommit()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var id = await CreatePlanAsync(client);
        using var close = Mutation(HttpMethod.Post, $"{Root}/{id}/close",
            """{"expectedRevision":1,"attribution":{"kind":"human"}}""", "\"1\"");
        using var abandon = Mutation(HttpMethod.Post, $"{Root}/{id}/abandon",
            """{"expectedRevision":1,"attribution":{"kind":"agent"}}""", "\"1\"");

        var results = await Task.WhenAll(client.SendAsync(close), client.SendAsync(abandon));

        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.PreconditionFailed);
        foreach (var response in results)
            response.Dispose();
    }

    [Fact]
    public async Task OpenApi_DescribesPlanLocationsEtagsAndMutationPreconditions()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var paths = document.RootElement.GetProperty("paths");
        var create = paths.GetProperty(Root).GetProperty("post");
        Assert.True(create.GetProperty("responses").GetProperty("201")
            .GetProperty("headers").TryGetProperty("Location", out _));
        var get = paths.GetProperty($"{Root}/{{id}}").GetProperty("get");
        Assert.True(get.GetProperty("responses").GetProperty("200")
            .GetProperty("headers").TryGetProperty("ETag", out _));
        var update = paths.GetProperty($"{Root}/{{id}}/title").GetProperty("put");
        var ifMatch = Assert.Single(update.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "If-Match");
        Assert.True(ifMatch.GetProperty("required").GetBoolean());
        var updateResponses = update.GetProperty("responses");
        Assert.True(updateResponses.TryGetProperty("428", out _));
        Assert.True(updateResponses.TryGetProperty("412", out _));
    }

    [Fact]
    public async Task OpenApi_DescribesEachPlanMutationRequestBody()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var root = document.RootElement;
        var cases = new (string Path, string Method, string[] Properties)[]
        {
            ($"{Root}/{{id}}/title", "put", ["title", "expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/body", "put", ["body", "expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/checklist", "post", ["text", "expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/checklist/{{itemId}}", "put", ["text", "expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/checklist/{{itemId}}", "delete", ["expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/checklist/order", "put", ["itemIds", "expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/checklist/{{itemId}}/checked", "put", ["isChecked", "expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/agreement", "post", ["expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/withdrawal", "post", ["expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/close", "post", ["expectedRevision", "attribution"]),
            ($"{Root}/{{id}}/abandon", "post", ["expectedRevision", "attribution"])
        };
        var schemaNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (path, method, properties) in cases)
        {
            var operation = root.GetProperty("paths").GetProperty(path).GetProperty(method);
            var schemaRef = operation.GetProperty("requestBody").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!;
            var schemaName = schemaRef.Split('/').Last();
            Assert.True(schemaNames.Add(schemaName), $"OpenAPI request schema '{schemaName}' is reused.");
            var actualProperties = root.GetProperty("components").GetProperty("schemas")
                .GetProperty(schemaName).GetProperty("properties").EnumerateObject()
                .Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(properties.Order(StringComparer.Ordinal), actualProperties);
            Assert.Contains("attribution", root.GetProperty("components").GetProperty("schemas")
                .GetProperty(schemaName).GetProperty("required").EnumerateArray()
                .Select(property => property.GetString()));
        }
    }

    [Fact]
    public async Task OpenApi_DescribesCallerAttributionWithoutClientHeaderRequirements()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var paths = document.RootElement.GetProperty("paths");
        var create = paths.GetProperty(Root).GetProperty("post");
        var createParameters = create.GetProperty("parameters").EnumerateArray().ToArray();
        Assert.Contains(createParameters, parameter =>
            parameter.GetProperty("name").GetString() == "Origin" && parameter.GetProperty("required").GetBoolean());
        Assert.DoesNotContain(createParameters, parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Client");

        var titleUpdate = paths.GetProperty($"{Root}/{{id}}/title").GetProperty("put");
        var updateParameters = titleUpdate.GetProperty("parameters").EnumerateArray().ToArray();
        Assert.Contains(updateParameters, parameter => parameter.GetProperty("name").GetString() == "Origin");
        Assert.Contains(updateParameters, parameter =>
            parameter.GetProperty("name").GetString() == "If-Match" && parameter.GetProperty("required").GetBoolean());
        Assert.DoesNotContain(updateParameters, parameter =>
            parameter.GetProperty("name").GetString() == "X-Cylon-Client");
    }

    [Fact]
    public async Task OpenApi_RequiresAttributionAndKindOnCreateRequest()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var create = document.RootElement.GetProperty("paths").GetProperty(Root).GetProperty("post");
        var createSchema = create.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!.Split('/').Last();
        var createRequest = schemas.GetProperty(createSchema);
        Assert.Contains("attribution", createRequest.GetProperty("required").EnumerateArray()
            .Select(property => property.GetString()));
        var attributionSchema = createRequest.GetProperty("properties").GetProperty("attribution");
        var attributionReference = attributionSchema.TryGetProperty("$ref", out var directReference)
            ? directReference.GetString()
            : attributionSchema.GetProperty("oneOf").EnumerateArray()
                .First(schema => schema.TryGetProperty("$ref", out _))
                .GetProperty("$ref").GetString();
        if (attributionReference is not null)
            attributionSchema = schemas.GetProperty(attributionReference.Split('/').Last());
        Assert.True(attributionSchema.TryGetProperty("required", out var required), attributionSchema.ToString());
        Assert.Contains("kind", required.EnumerateArray().Select(property => property.GetString()));
    }

    private static async Task<Guid> CreatePlanAsync(HttpClient client)
    {
        return await CreatePlanAsync(client, "agent");
    }

    private static async Task<Guid> CreatePlanThroughLegacyCommandAsync(ApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var command = new CreatePlanCommand(
            "Plan",
            "",
            new Cylon.Application.Contracts.MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow));
        var result = await services.GetRequiredService<ICommandBus>()
            .SendAsync<CreatePlanCommand, PlanIdResponse>(command);
        Assert.True(result.IsSuccessGetValue(out var planId));
        return planId.Id;
    }

    private static async Task<Guid> CreatePlanAsync(HttpClient client, string kind)
    {
        var body = JsonSerializer.Serialize(new
        {
            title = "Plan",
            body = "",
            attribution = new { kind, label = "api test" }
        });
        using var request = MutationWithoutClientHeader(HttpMethod.Post, Root, body);
        using var response = await client.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.Created,
            $"Expected plan creation, received {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task SendMutationAsync(
        HttpClient client, HttpMethod method, string path, string body, int version)
    {
        using var request = Mutation(method, path, body, $"\"{version}\"");
        using var response = await client.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"Expected plan mutation, received {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<JsonDocument> ReadPlanAsync(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"{Root}/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
    }

    private static async Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(ApiFactory factory, Guid id)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAsync(id);
    }

    private static HttpRequestMessage Mutation(
        HttpMethod method, string path, string body, string? version = null)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Origin", "http://localhost");
        if (version is not null)
            request.Headers.TryAddWithoutValidation("If-Match", version);
        return request;
    }

    private static HttpRequestMessage MutationWithoutClientHeader(
        HttpMethod method, string path, string body, string? version = null)
        => Mutation(method, path, body, version);

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }
}
