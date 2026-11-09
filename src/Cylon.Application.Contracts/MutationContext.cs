namespace Cylon.Application.Contracts;

public sealed record MutationContext(Guid ActorId, DateTimeOffset Now);
