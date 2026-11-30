using System.Text.Json;
using Cylon.Domain.WorkActors;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteAgentProfileStore(SqliteTransaction transaction)
    : SqliteSnapshotStore<AgentProfile, AgentProfileId>(transaction)
{
    protected override Guid Id(AgentProfile item) => item.Id.Value;
    protected override Guid Id(AgentProfileId id) => id.Value;
    protected override int Version(AgentProfile item) => 1;
    protected override Result<Unit> ValidateAdd(AgentProfile item) => Result<Unit>.Success();
    protected override Result<Unit> ValidateChange(AgentProfile item, AgentProfile original) =>
        Error.Validation("Agent profiles are immutable.").ToFailureResult<Unit>();
    protected override StoredSnapshot? Current(Guid id) =>
        Context.AgentProfiles.AsNoTracking().Where(profile => profile.Id == id.ToString())
            .Select(profile => (StoredSnapshot?)new StoredSnapshot(profile.Version, profile.Payload)).SingleOrDefault();
    protected override void Insert(AgentProfile item, string payload)
    {
        Context.AgentProfiles.Add(new() { Id = Id(item).ToString(), Version = Version(item), Payload = payload });
        Context.SaveChanges();
    }
    protected override bool Update(AgentProfile item, string payload, int expectedVersion, string expectedPayload) => false;
    protected override AgentProfile Deserialize(string payload)
    {
        var data = JsonSerializer.Deserialize<Snapshot>(payload)
            ?? throw new InvalidOperationException("The stored profile is invalid.");
        return AgentProfile.New(data.Id, data.Name, data.Provider, data.Model).Value
            ?? throw new InvalidOperationException("The stored profile is invalid.");
    }

    private sealed record Snapshot(AgentProfileId Id, string Name, string Provider, string Model);
}
