using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal abstract class SqliteSnapshotStore<T, TId>(SqliteTransaction transaction)
    : IStore<T, TId> where T : class, IAggregateRoot
{
    private readonly ConditionalWeakTable<T, Provenance> _loaded = new();
    protected SqlitePersistenceContext Context => transaction.Context;
    protected abstract Guid Id(T item);
    protected abstract Guid Id(TId id);
    protected abstract int Version(T item);
    protected abstract T Deserialize(string payload);
    protected abstract Result<Unit> ValidateAdd(T item);
    protected abstract Result<Unit> ValidateChange(T item, T original);
    protected abstract StoredSnapshot? Current(Guid id);
    protected abstract void Insert(T item, string payload);
    protected abstract bool Update(T item, string payload, int expectedVersion, string expectedPayload);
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
        Insert(item, payload);
        return Result<Unit>.Success();
    }

    public Task<Result<T>> LoadAsync(TId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var current = Current(Id(id));
        if (current is null)
            return Task.FromResult(Error.NotFound(typeof(T).Name, Id(id).ToString()).ToFailureResult<T>());
        var item = Deserialize(current.Value.Payload);
        if (Id(item) != Id(id) || Version(item) != current.Value.Version)
            throw new InvalidOperationException("The stored aggregate identity or version is invalid.");
        _loaded.Add(item, new Provenance(current.Value.Payload, current.Value.Version));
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
        var expectedItem = Deserialize(expected);
        var current = Current(Id(item));
        if (current is null || current.Value.Payload != expected
            || current.Value.Version != Version(expectedItem) || Id(expectedItem) != Id(item))
            return Error.Validation("The aggregate changed after it was loaded.").ToFailureResult<Unit>();
        var payload = Serialize(item);
        if (payload == expected)
            return Result<Unit>.Success();
        if (provenance.Version == int.MaxValue || Version(item) != provenance.Version + 1)
            return Error.Validation("A changed aggregate must increase its version once.").ToFailureResult<Unit>();
        var validation = ValidateChange(item, expectedItem);
        if (validation.IsFailure)
            return validation;
        Deserialize(payload);
        if (!Update(item, payload, current.Value.Version, expected))
            return Error.Validation("The aggregate changed after it was loaded.").ToFailureResult<Unit>();
        transaction.SetSavedSnapshot(provenance, payload);
        return Result<Unit>.Success();
    }

    protected readonly record struct StoredSnapshot(int Version, string Payload);

    private sealed record Provenance(string Payload, int Version);
}
