using Cylon.Domain.WorkActors;

namespace Cylon.Domain;

public sealed record MutationContext(WorkActorId ActorId, DateTimeOffset Now);
