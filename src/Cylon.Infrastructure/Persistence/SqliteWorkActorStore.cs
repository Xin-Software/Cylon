using System.Text.Json;
using Cylon.Domain.WorkActors;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkActorStore(SqliteTransaction transaction)
    : SqliteSnapshotStore<WorkActor, WorkActorId>(transaction)
{
    protected override Guid Id(WorkActor item) => item.Id.Value;
    protected override Guid Id(WorkActorId id) => id.Value;
    protected override int Version(WorkActor item) => item.Version;
    protected override Result<Unit> ValidateAdd(WorkActor item) => item.IsActive
        ? Result<Unit>.Success()
        : Error.Validation("A new actor must be active.").ToFailureResult<Unit>();
    protected override Result<Unit> ValidateChange(WorkActor item, WorkActor original) =>
        item.Kind == original.Kind && item.ProfileId == original.ProfileId
        && (!item.IsActive || original.IsActive)
            ? Result<Unit>.Success()
            : Error.Validation("Actor kind, profile, and deactivation are permanent.").ToFailureResult<Unit>();
    protected override StoredSnapshot? Current(Guid id) =>
        Context.WorkActors.AsNoTracking().Where(actor => actor.Id == id.ToString())
            .Select(actor => (StoredSnapshot?)new StoredSnapshot(actor.Version, actor.Payload)).SingleOrDefault();
    protected override void Insert(WorkActor item, string payload)
    {
        Context.WorkActors.Add(new()
        {
            Id = Id(item).ToString(),
            Version = Version(item),
            ProfileId = item.ProfileId?.Value.ToString(),
            Payload = payload
        });
        Context.SaveChanges();
    }
    protected override bool Update(WorkActor item, string payload, int expectedVersion, string expectedPayload) =>
        Context.WorkActors.Where(actor => actor.Id == Id(item).ToString()
                && actor.Version == expectedVersion && actor.Payload == expectedPayload)
            .ExecuteUpdate(setters => setters
                .SetProperty(actor => actor.Version, Version(item))
                .SetProperty(actor => actor.Payload, payload)) == 1;

    protected override WorkActor Deserialize(string payload)
    {
        var data = JsonSerializer.Deserialize<Snapshot>(payload)
            ?? throw new InvalidOperationException("The stored actor is invalid.");
        return WorkActor.New(data.Id, data.Kind, data.DisplayName, data.ProfileId, data.Version, data.IsActive).Value
            ?? throw new InvalidOperationException("The stored actor is invalid.");
    }

    private sealed record Snapshot(WorkActorId Id, WorkActorKind Kind, string DisplayName,
        AgentProfileId? ProfileId, int Version, bool IsActive);
}
