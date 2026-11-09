using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkActors;

public sealed record CreateWorkActorCommand(
    string DisplayName, AgentProfileId? ProfileId, MutationContext Context) : ICommand<WorkActorId>;
