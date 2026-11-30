using Cylon.Application.Auditing;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Auditing;

public sealed class AuditEventHandlerTests
{
    [Theory]
    [InlineData(false, AttributionKind.Agent, "  copilot  ")]
    [InlineData(true, AttributionKind.Human, null)]
    public async Task HandleAsync_CallerEvent_SnapshotsClaimsWithoutLegacyActor(
        bool knowledge, AttributionKind kind, string? label)
    {
        var attribution = CallerAttribution.CreateCaller(kind, label).Value!;
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var context = MutationContext.ForCaller(attribution, now);
        Event domainEvent = knowledge
            ? new CallerKnowledgeEvent(Guid.NewGuid(), context)
            : new CallerWorkEvent(Guid.NewGuid(), context);
        var log = new CapturingAuditLog();

        var result = await new AuditEventHandler(log).HandleAsync(domainEvent);

        Assert.True(result.IsSuccess);
        var entry = Assert.Single(log.Entries);
        Assert.Null(entry.ActorId);
        Assert.Equal(attribution, entry.Attribution);
        Assert.Equal(now, entry.OccurredAtUtc);
        Assert.Equal(2, entry.SchemaVersion);
        using var payload = System.Text.Json.JsonDocument.Parse(entry.SerializedPayload);
        Assert.Equal((int)kind, payload.RootElement.GetProperty("Attribution").GetProperty("Kind").GetInt32());
        Assert.Equal(label, payload.RootElement.GetProperty("Attribution").GetProperty("Label").GetString());
        Assert.Equal((int)AttributionSource.Caller,
            payload.RootElement.GetProperty("Attribution").GetProperty("Source").GetInt32());
        Assert.False(payload.RootElement.TryGetProperty("ActorId", out _));
        Assert.False(payload.RootElement.TryGetProperty("Actor", out _));
    }

    [Fact]
    public async Task HandleAsync_WorkDomainEvent_AppendsConcretePayloadAndMetadata()
    {
        var actorId = new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var occurredAtUtc = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);
        var item = WorkItem.New(
            new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000002")),
            null,
            "Title",
            "Description",
            1,
            WorkItemStatus.Backlog,
            WorkItemKind.General,
            [],
            [],
            occurredAtUtc,
            null,
            null,
            0
        ).Value!;
        var workEvent = new WorkItemCreated(item, new MutationContext(actorId, occurredAtUtc));
        var log = new CapturingAuditLog();
        var handler = new AuditEventHandler(log);

        var result = await handler.HandleAsync(workEvent);

        Assert.True(result.IsSuccess);
        var entry = Assert.Single(log.Entries);
        Assert.Equal(item.Id.Value, entry.AggregateId);
        Assert.Equal(nameof(WorkItem), entry.AggregateType);
        Assert.Equal(item.Version, entry.AggregateVersion);
        Assert.Equal(actorId, entry.ActorId);
        Assert.Equal(occurredAtUtc, entry.OccurredAtUtc);
        Assert.Equal(typeof(WorkItemCreated).FullName, entry.EventType);
        Assert.Equal(1, entry.SchemaVersion);
        Assert.Contains("\"Title\":\"Title\"", entry.SerializedPayload);
        Assert.Contains($"\"ActorId\":{{\"Value\":\"{actorId.Value}\"}}", entry.SerializedPayload);
        Assert.DoesNotContain("\"Attribution\"", entry.SerializedPayload);
        Assert.Equal(CallerAttribution.UnknownLegacy(), entry.Attribution);
    }

    [Fact]
    public async Task HandleAsync_LegacyKnowledgeEvent_PreservesActorAndOriginalPayloadShape()
    {
        var actor = "00000000-0000-0000-0000-000000000001";
        var id = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var log = new CapturingAuditLog();

        var result = await new AuditEventHandler(log).HandleAsync(new LegacyKnowledgeEvent(id, actor, now));

        Assert.True(result.IsSuccess);
        var entry = Assert.Single(log.Entries);
        Assert.Equal(new WorkActorId(Guid.Parse(actor)), entry.ActorId);
        Assert.Equal(CallerAttribution.UnknownLegacy(), entry.Attribution);
        Assert.Equal(1, entry.SchemaVersion);
        Assert.Equal(
            $$"""{"DocumentId":{"Value":"{{id}}"},"Reference":{"Kind":10,"Value":"audit-test"},"Actor":"{{actor}}","Revision":1,"OccurredAtUtc":"2026-11-10T12:00:00+00:00"}""",
            entry.SerializedPayload);
    }

    [Fact]
    public async Task HandleAsync_UnsupportedEvent_ReturnsFailureWithoutAppending()
    {
        var log = new CapturingAuditLog();
        var handler = new AuditEventHandler(log);

        var result = await ((IEventHandler<Event>)handler).HandleAsync(new UnsupportedEvent());

        Assert.True(result.IsFailure);
        Assert.Empty(log.Entries);
    }

    private sealed record UnsupportedEvent : Event;

    private sealed record CallerWorkEvent : WorkDomainEvent
    {
        public CallerWorkEvent(Guid id, MutationContext context)
            : base(id, nameof(WorkItem), context, 1) { }
    }

    private sealed record CallerKnowledgeEvent : KnowledgeDomainEvent
    {
        public CallerKnowledgeEvent(Guid id, MutationContext context)
            : base(new KnowledgeDocumentId(id), KnowledgeReference.Concept("audit-test").Value!, context, 1) { }
    }

    private sealed record LegacyKnowledgeEvent : KnowledgeDomainEvent
    {
        public LegacyKnowledgeEvent(Guid id, string actor, DateTimeOffset now)
            : base(new KnowledgeDocumentId(id), KnowledgeReference.Concept("audit-test").Value!, actor, 1, now) { }
    }

    private sealed class CapturingAuditLog : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task<Result<Unit>> AppendAsync(
            AuditEntry entry,
            CancellationToken cancellationToken = default
        )
        {
            Entries.Add(entry);
            return Task.FromResult(Result<Unit>.Success(Unit.Value));
        }

        public Task<IReadOnlyList<AuditEntry>> ReadAsync(
            Guid aggregateId,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<AuditEntry>>(Entries.Where(entry => entry.AggregateId == aggregateId).ToArray());

        public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<AuditEntry>>(Entries.ToArray());
    }
}
