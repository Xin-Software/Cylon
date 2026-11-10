using Cylon.Application.Contracts;
using Xin.Libs.Framework;

namespace Cylon.Application.Contracts.WorkActors;

public sealed record WorkActorIdResponse(Guid Id);

public sealed record AgentProfileIdResponse(Guid Id);

public sealed record CreateWorkActorCommand(
    string DisplayName, Guid? ProfileId, MutationContext Context, Guid? Id = null) : ICommand<WorkActorIdResponse>;

public sealed record GetWorkActorQuery(Guid Id) : IQuery<WorkActorReadModel>;

public sealed record WorkActorReadModel(
    Guid Id, WorkActorKind Kind, string DisplayName, Guid? ProfileId, bool IsActive, int Version);

public sealed record EnsureDefaultHumanCommand : ICommand<WorkActorIdResponse>;

public sealed record CreateAgentProfileCommand(
    string Name, string Provider, string Model, MutationContext Context) : ICommand<AgentProfileIdResponse>;

public enum WorkActorKind
{
    Human = 10,
    Agent = 20
}
