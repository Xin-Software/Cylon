using Cylon.Application.Contracts.WorkActors;
using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkActors;

public sealed class EnsureDefaultHumanHandler(
    IStore<WorkActor, WorkActorId> actors, ICommandBus commands, TimeProvider timeProvider)
    : ICommandHandler<EnsureDefaultHumanCommand, WorkActorIdResponse>
{
    public static readonly Guid DefaultHumanActorId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    public static readonly Guid BootstrapAuditActorId = Guid.Parse("00000000-0000-4000-8000-000000000001");

    public async Task<Result<WorkActorIdResponse>> HandleAsync(
        EnsureDefaultHumanCommand command, CancellationToken cancellationToken = default)
    {
        var existing = await actors.LoadAsync(new WorkActorId(DefaultHumanActorId), cancellationToken);
        if (existing.IsSuccessGetValue(out var actor))
            return actor.Kind == Domain.WorkActors.WorkActorKind.Human && actor.IsActive
                ? new WorkActorIdResponse(actor.Id.Value).ToResult()
                : Error.Business("The reserved default Human ID belongs to an inactive or non-human actor.")
                    .ToFailureResult<WorkActorIdResponse>();
        if (existing.Error is not NotFoundError)
            return existing.Error.ToFailureResult<WorkActorIdResponse>();

        return await commands.SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(
            new CreateWorkActorCommand("Human", null,
                new Contracts.MutationContext(BootstrapAuditActorId, timeProvider.GetUtcNow()), DefaultHumanActorId),
            cancellationToken);
    }
}
