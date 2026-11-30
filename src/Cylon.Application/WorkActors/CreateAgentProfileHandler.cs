using Cylon.Application.Contracts.WorkActors;
using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using CreateAgentProfileCommand = Cylon.Application.Contracts.WorkActors.CreateAgentProfileCommand;

namespace Cylon.Application.WorkActors;

public sealed class CreateAgentProfileHandler(
    IStore<AgentProfile, AgentProfileId> profiles, IEventSink eventSink)
    : ICommandHandler<CreateAgentProfileCommand, AgentProfileIdResponse>
{
    public Task<Result<AgentProfileIdResponse>> HandleAsync(
        CreateAgentProfileCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.Context is null)
            return Task.FromResult(Error.Validation("A mutation context is required.")
                .ToFailureResult<AgentProfileIdResponse>());
        var creation = AgentProfileMutations.Create(
            command.Name, command.Provider, command.Model, command.Context.ToDomain());
        if (!creation.IsSuccessGetValue(out var created))
            return Task.FromResult(creation.Error.ToFailureResult<AgentProfileIdResponse>());
        var (profile, events) = created;
        var added = profiles.Add(profile);
        if (added.IsFailure)
            return Task.FromResult(added.Error.ToFailureResult<AgentProfileIdResponse>());
        eventSink.AddRange(events);
        return Task.FromResult(new AgentProfileIdResponse(profile.Id.Value).ToResult());
    }
}
