using System.Globalization;
using System.Text.Json;
using Cylon.Application.Auditing;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Infrastructure.Persistence;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Auditing;

internal sealed class SqliteAuditLog(SqliteTransaction transaction) : IAuditLog
{
    public Task<Result<Unit>> AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("An audit entry can only be appended inside a unit of work.").ToFailureResult<Unit>());

        transaction.Context.AuditEntries.Add(new AuditEntryModel
        {
            EntryId = entry.EntryId.ToString(),
            AggregateType = entry.AggregateType,
            AggregateId = entry.AggregateId.ToString(),
            AggregateVersion = entry.AggregateVersion,
            ActorId = entry.ActorId?.Value.ToString(),
            Attribution = JsonSerializer.Serialize(entry.Attribution),
            OccurredAt = entry.OccurredAtUtc.ToString("O", CultureInfo.InvariantCulture),
            EventType = entry.EventType,
            SchemaVersion = entry.SchemaVersion,
            Payload = entry.SerializedPayload
        });
        transaction.Context.SaveChanges();
        return Task.FromResult(Result<Unit>.Success());
    }

    public Task<IReadOnlyList<AuditEntry>> ReadAsync(Guid aggregateId, CancellationToken cancellationToken = default) =>
        ReadEntriesAsync(aggregateId, cancellationToken);

    public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(CancellationToken cancellationToken = default) =>
        ReadEntriesAsync(null, cancellationToken);

    private Task<IReadOnlyList<AuditEntry>> ReadEntriesAsync(Guid? aggregateId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = transaction.Context.AuditEntries.AsNoTracking();
        if (aggregateId.HasValue)
            query = query.Where(entry => entry.AggregateId == aggregateId.Value.ToString());
        var entries = query.OrderBy(entry => entry.Sequence).ToArray().Select(entry => new AuditEntry(
            Guid.Parse(entry.EntryId), entry.AggregateType, Guid.Parse(entry.AggregateId),
            entry.AggregateVersion, entry.ActorId is null ? null : new WorkActorId(Guid.Parse(entry.ActorId)),
            DateTimeOffset.Parse(entry.OccurredAt, CultureInfo.InvariantCulture),
            entry.EventType, entry.SchemaVersion, entry.Payload)
        {
            Attribution = ReadAttribution(entry.Attribution)
        }).ToArray();
        return Task.FromResult<IReadOnlyList<AuditEntry>>(entries);
    }

    private static CallerAttribution ReadAttribution(string? payload)
    {
        if (payload is null)
            return CallerAttribution.UnknownLegacy();

        var snapshot = JsonSerializer.Deserialize<AttributionSnapshot>(payload)
            ?? throw new InvalidOperationException("The audit attribution snapshot is missing.");
        return (snapshot.Source switch
        {
            AttributionSource.Caller => CallerAttribution.CreateCaller(snapshot.Kind, snapshot.Label),
            AttributionSource.Legacy => CallerAttribution.CreateLegacy(snapshot.Kind, snapshot.Label),
            _ => throw new InvalidOperationException("The audit attribution source is invalid.")
        }).ToValueOrThrow();
    }

    private sealed record AttributionSnapshot(AttributionKind Kind, string? Label, AttributionSource Source);
}
