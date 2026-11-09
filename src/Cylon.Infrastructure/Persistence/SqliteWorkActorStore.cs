using System.Text.Json;
using Cylon.Domain.WorkActors;
using Microsoft.Data.Sqlite;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkActorStore(SqliteTransaction transaction)
    : SqliteSnapshotStore<WorkActor, WorkActorId>(transaction, "work_actors")
{
    protected override Guid Id(WorkActor item) => item.Id.Value;
    protected override Guid Id(WorkActorId id) => id.Value;
    protected override int Version(WorkActor item) => item.Version;
    protected override string ExtraColumns => ", profile_id";
    protected override string ExtraValues => ", $profile";
    protected override void AddParameters(SqliteCommand command, WorkActor item) =>
        command.Parameters.AddWithValue("$profile", (object?)item.ProfileId?.Value.ToString() ?? DBNull.Value);
    protected override Result<Unit> ValidateAdd(WorkActor item) => item.IsActive
        ? Result<Unit>.Success()
        : Error.Validation("A new actor must be active.").ToFailureResult<Unit>();
    protected override Result<Unit> ValidateChange(WorkActor item, WorkActor original) =>
        item.Kind == original.Kind && item.ProfileId == original.ProfileId
        && (!item.IsActive || original.IsActive)
            ? Result<Unit>.Success()
            : Error.Validation("Actor kind, profile, and deactivation are permanent.").ToFailureResult<Unit>();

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
