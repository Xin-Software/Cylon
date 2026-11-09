using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkActors;

public sealed class CreateWorkActorHandler(
    IStore<WorkActor, WorkActorId> actors, IStore<AgentProfile, AgentProfileId> profiles, IEventSink eventSink)
    : ICommandHandler<CreateWorkActorCommand, WorkActorId>
{
    public async Task<Result<WorkActorId>> HandleAsync(
        CreateWorkActorCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.ProfileId is { } profileId)
        {
            var profile = await profiles.LoadAsync(profileId, cancellationToken);
            if (profile.IsFailure)
                return profile.Error.ToFailureResult<WorkActorId>();
        }
        var creation = command.ProfileId is { } id
            ? WorkActorMutations.CreateAgent(command.DisplayName, id, command.Context)
            : WorkActorMutations.CreateHuman(command.DisplayName, command.Context);
        if (!creation.IsSuccessGetValue(out var created))
            return creation.Error.ToFailureResult<WorkActorId>();
        var (actor, events) = created;
        var added = actors.Add(actor);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkActorId>();
        eventSink.AddRange(events);
        return actor.Id.ToResult();
    }
}
