using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkActors;

public sealed class CreateAgentProfileHandler(
    IStore<AgentProfile, AgentProfileId> profiles, IEventSink eventSink)
    : ICommandHandler<CreateAgentProfileCommand, AgentProfileId>
{
    public Task<Result<AgentProfileId>> HandleAsync(
        CreateAgentProfileCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var creation = AgentProfileMutations.Create(command.Name, command.Provider, command.Model, command.Context);
        if (!creation.IsSuccessGetValue(out var created))
            return Task.FromResult(creation.Error.ToFailureResult<AgentProfileId>());
        var (profile, events) = created;
        var added = profiles.Add(profile);
        if (added.IsFailure)
            return Task.FromResult(added.Error.ToFailureResult<AgentProfileId>());
        eventSink.AddRange(events);
        return Task.FromResult(profile.Id.ToResult());
    }
}
