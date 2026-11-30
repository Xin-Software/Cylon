namespace Cylon.Application.Contracts.Knowledge;

public sealed record KnowledgeWorkspaceIdentity(Guid Id)
{
    public const string Header = "X-Cylon-Workspace";
}
