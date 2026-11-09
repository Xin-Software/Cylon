using System.Globalization;
using Cylon.Application.Auditing;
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
            ActorId = entry.ActorId.Value.ToString(),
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
            entry.AggregateVersion, new WorkActorId(Guid.Parse(entry.ActorId)),
            DateTimeOffset.Parse(entry.OccurredAt, CultureInfo.InvariantCulture),
            entry.EventType, entry.SchemaVersion, entry.Payload)).ToArray();
        return Task.FromResult<IReadOnlyList<AuditEntry>>(entries);
    }
}
