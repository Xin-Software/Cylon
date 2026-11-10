using Cylon.Application.Contracts.WorkActors;
using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using CreateWorkActorCommand = Cylon.Application.Contracts.WorkActors.CreateWorkActorCommand;

namespace Cylon.Application.WorkActors;

public sealed class CreateWorkActorHandler(
    IStore<WorkActor, WorkActorId> actors, IStore<AgentProfile, AgentProfileId> profiles, IEventSink eventSink)
    : ICommandHandler<CreateWorkActorCommand, WorkActorIdResponse>
{
    public async Task<Result<WorkActorIdResponse>> HandleAsync(
        CreateWorkActorCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.Context is null)
            return Error.Validation("A mutation context is required.").ToFailureResult<WorkActorIdResponse>();
        if (command.ProfileId is { } profileId)
        {
            var profile = await profiles.LoadAsync(new AgentProfileId(profileId), cancellationToken);
            if (profile.IsFailure)
                return profile.Error.ToFailureResult<WorkActorIdResponse>();
        }
        var actorId = command.Id is { } requestedId ? new WorkActorId(requestedId) : (WorkActorId?)null;
        var creation = command.ProfileId is { } id
            ? WorkActorMutations.CreateAgent(command.DisplayName, new AgentProfileId(id), command.Context.ToDomain(), actorId)
            : WorkActorMutations.CreateHuman(command.DisplayName, command.Context.ToDomain(), actorId);
        if (!creation.IsSuccessGetValue(out var created))
            return creation.Error.ToFailureResult<WorkActorIdResponse>();
        var (actor, events) = created;
        var added = actors.Add(actor);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkActorIdResponse>();
        eventSink.AddRange(events);
        return new WorkActorIdResponse(actor.Id.Value).ToResult();
    }
}
