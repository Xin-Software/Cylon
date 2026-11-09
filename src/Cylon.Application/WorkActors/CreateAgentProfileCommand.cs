using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;

namespace Cylon.Application.WorkActors;

public sealed record CreateAgentProfileCommand(
    string Name, string Provider, string Model, MutationContext Context) : ICommand<AgentProfileId>;
