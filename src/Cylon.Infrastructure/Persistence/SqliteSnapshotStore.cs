using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal abstract class SqliteSnapshotStore<T, TId>(SqliteTransaction transaction, string table)
    : IStore<T, TId> where T : class
{
    private readonly ConditionalWeakTable<T, Provenance> _loaded = new();
    protected SqliteTransaction Transaction => transaction;
    protected abstract Guid Id(T item);
    protected abstract Guid Id(TId id);
    protected abstract int Version(T item);
    protected abstract T Deserialize(string payload);
    protected abstract Result<Unit> ValidateAdd(T item);
    protected abstract Result<Unit> ValidateChange(T item, T original);
    protected virtual string ExtraColumns => "";
    protected virtual string ExtraValues => "";
    protected virtual string ExtraUpdates => "";
    protected virtual void AddParameters(SqliteCommand command, T item) { }
    private static string Serialize(T item) => JsonSerializer.Serialize(item);

    public Result<Unit> Add(T item)
    {
        if (!transaction.IsActive)
            return Error.Validation("Store writes require an active unit of work.").ToFailureResult<Unit>();
        if (Current(Id(item)) is not null)
            return Error.Business("The aggregate already exists.").ToFailureResult<Unit>();
        if (Version(item) != 1)
            return Error.Validation("A new aggregate must have version one.").ToFailureResult<Unit>();
        var validation = ValidateAdd(item);
        if (validation.IsFailure)
            return validation;
        var payload = Serialize(item);
        Deserialize(payload);
        using var command = transaction.Command(
            $"INSERT INTO {table} (id, version, payload{ExtraColumns}) VALUES ($id, $version, $payload{ExtraValues})");
        Parameters(command, item, payload);
        command.ExecuteNonQuery();
        return Result<Unit>.Success();
    }

    public Task<Result<T>> LoadAsync(TId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payload = Current(Id(id));
        if (payload is null)
            return Task.FromResult(Error.NotFound(typeof(T).Name, Id(id).ToString()).ToFailureResult<T>());
        var item = Deserialize(payload);
        _loaded.Add(item, new Provenance(payload, Version(item)));
        return Task.FromResult(item.ToResult());
    }

    public Task<Result<Unit>> SaveAsync(T item, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Save(item));
    }

    private Result<Unit> Save(T item)
    {
        if (!transaction.IsActive || !_loaded.TryGetValue(item, out var provenance))
            return Error.Validation("Save requires an active unit of work and the loaded store instance.").ToFailureResult<Unit>();
        var expected = transaction.SavedSnapshot(provenance, provenance.Payload);
        var current = Current(Id(item));
        if (current != expected)
            return Error.Validation("The aggregate changed after it was loaded.").ToFailureResult<Unit>();
        var payload = Serialize(item);
        if (payload == expected)
            return Result<Unit>.Success();
        if (provenance.Version == int.MaxValue || Version(item) != provenance.Version + 1)
            return Error.Validation("A changed aggregate must increase its version once.").ToFailureResult<Unit>();
        var validation = ValidateChange(item, Deserialize(expected));
        if (validation.IsFailure)
            return validation;
        Deserialize(payload);
        using var command = transaction.Command(
            $"UPDATE {table} SET version = $version, payload = $payload{ExtraUpdates} WHERE id = $id AND version = $expectedVersion AND payload = $expectedPayload");
        Parameters(command, item, payload);
        command.Parameters.AddWithValue("$expectedVersion", Version(Deserialize(expected)));
        command.Parameters.AddWithValue("$expectedPayload", expected);
        if (command.ExecuteNonQuery() != 1)
            return Error.Validation("The aggregate changed after it was loaded.").ToFailureResult<Unit>();
        transaction.SetSavedSnapshot(provenance, payload);
        return Result<Unit>.Success();
    }

    private string? Current(Guid id)
    {
        using var command = transaction.Command($"SELECT version, payload FROM {table} WHERE id = $id");
        command.Parameters.AddWithValue("$id", id.ToString());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        var payload = reader.GetString(1);
        var item = Deserialize(payload);
        if (Id(item) != id || Version(item) != reader.GetInt32(0))
            throw new InvalidOperationException("The stored aggregate identity or version is invalid.");
        return payload;
    }

    private void Parameters(SqliteCommand command, T item, string payload)
    {
        command.Parameters.AddWithValue("$id", Id(item).ToString());
        command.Parameters.AddWithValue("$version", Version(item));
        command.Parameters.AddWithValue("$payload", payload);
        AddParameters(command, item);
    }

    private sealed record Provenance(string Payload, int Version);
}
