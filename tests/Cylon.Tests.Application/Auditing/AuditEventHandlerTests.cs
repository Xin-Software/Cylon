using Cylon.Application.Auditing;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Auditing;

public sealed class AuditEventHandlerTests
{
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
