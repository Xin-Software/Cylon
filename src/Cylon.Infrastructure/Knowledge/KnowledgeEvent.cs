using Cylon.Application.Contracts.Knowledge;

namespace Cylon.Infrastructure.Knowledge;

public sealed record WorkspaceAliasState(string Reference, string CreatedAt);

public sealed record WorkspaceRelationshipState(KnowledgeRelationshipReadModel Edge, string CreatedAt);

public sealed record WorkspaceDocumentState(
    Guid Id, string Reference, string Kind, string Markdown, string Title, string Description,
    string Lifecycle, int Revision, string CreatedAt, string? UpdatedAt, string ContentHash,
    string? Type, IReadOnlyList<string> Tags, IReadOnlyList<KnowledgeSourceLink> Sources,
    IReadOnlyList<WorkspaceAliasState> Aliases, IReadOnlyList<WorkspaceRelationshipState> Relationships);

public sealed record KnowledgeEvent(WorkspaceDocumentState Document, IReadOnlyList<string> Parents);

public sealed record KnowledgeEventFile(string Id, byte[] Bytes);

public sealed record KnowledgeReplayResult(
    IReadOnlyDictionary<Guid, WorkspaceDocumentState> Documents,
    IReadOnlyDictionary<Guid, IReadOnlyList<string>> Leaves);
