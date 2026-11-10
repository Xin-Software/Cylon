using Cylon.Application.Contracts.WorkActors;
using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkActors;

public sealed class GetWorkActorHandler(IStore<WorkActor, WorkActorId> actors)
    : IQueryHandler<GetWorkActorQuery, WorkActorReadModel>
{
    public async Task<Result<WorkActorReadModel>> HandleAsync(
        GetWorkActorQuery query, CancellationToken cancellationToken = default)
    {
        var result = await actors.LoadAsync(new WorkActorId(query.Id), cancellationToken);
        if (!result.IsSuccessGetValue(out var actor))
            return result.Error.ToFailureResult<WorkActorReadModel>();
        return new WorkActorReadModel(
            actor.Id.Value, (Contracts.WorkActors.WorkActorKind)(int)actor.Kind,
            actor.DisplayName, actor.ProfileId?.Value, actor.IsActive, actor.Version).ToResult();
    }
}
