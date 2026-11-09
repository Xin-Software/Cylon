using System.Globalization;
using Cylon.Application.Auditing;
using Cylon.Domain.WorkActors;
using Cylon.Infrastructure.Persistence;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Auditing;

internal sealed class SqliteAuditLog(SqliteTransaction transaction) : IAuditLog
{
    public Task<Result<Unit>> AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("An audit entry can only be appended inside a unit of work.").ToFailureResult<Unit>());

        using var command = transaction.Command("""
            INSERT INTO audit_entries
                (entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id, occurred_at, event_type, schema_version, payload)
            VALUES ($entry, $type, $aggregate, $version, $actor, $occurred, $event, $schema, $payload)
            """);
        command.Parameters.AddWithValue("$entry", entry.EntryId.ToString());
        command.Parameters.AddWithValue("$type", entry.AggregateType);
        command.Parameters.AddWithValue("$aggregate", entry.AggregateId.ToString());
        command.Parameters.AddWithValue("$version", entry.AggregateVersion);
        command.Parameters.AddWithValue("$actor", entry.ActorId.Value.ToString());
        command.Parameters.AddWithValue("$occurred", entry.OccurredAtUtc.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$event", entry.EventType);
        command.Parameters.AddWithValue("$schema", entry.SchemaVersion);
        command.Parameters.AddWithValue("$payload", entry.SerializedPayload);
        command.ExecuteNonQuery();
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }

    public Task<IReadOnlyList<AuditEntry>> ReadAsync(Guid aggregateId, CancellationToken cancellationToken = default) =>
        ReadEntriesAsync(aggregateId, cancellationToken);

    public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(CancellationToken cancellationToken = default) =>
        ReadEntriesAsync(null, cancellationToken);

    private Task<IReadOnlyList<AuditEntry>> ReadEntriesAsync(Guid? aggregateId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var command = transaction.Command("""
            SELECT entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id, occurred_at, event_type, schema_version, payload
            FROM audit_entries WHERE ($aggregate IS NULL OR aggregate_id = $aggregate) ORDER BY sequence
            """);
        command.Parameters.AddWithValue("$aggregate", (object?)aggregateId?.ToString() ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        var entries = new List<AuditEntry>();
        while (reader.Read())
            entries.Add(new AuditEntry(
                Guid.Parse(reader.GetString(0)), reader.GetString(1), Guid.Parse(reader.GetString(2)),
                reader.GetInt32(3), new WorkActorId(Guid.Parse(reader.GetString(4))),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                reader.GetString(6), reader.GetInt32(7), reader.GetString(8)));
        return Task.FromResult<IReadOnlyList<AuditEntry>>(entries);
    }
}
