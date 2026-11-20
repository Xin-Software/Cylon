using Cylon.Application.Contracts;
using Xin.Libs.Framework;

namespace Cylon.Application.Contracts.Knowledge;

public sealed record GetKnowledgeDocumentQuery(
    string Reference,
    int? Revision = null,
    int? FirstLine = null,
    int? LastLine = null,
    string? ContinuationToken = null) : IQuery<KnowledgeDocumentReadModel>;

public sealed record ListKnowledgeDocumentsQuery(
    string? PathPrefix = null,
    int PageSize = 50,
    string? ContinuationToken = null,
    string? SourcePath = null,
    string? Tag = null) : IQuery<KnowledgeDocumentPage>;

public sealed record ListKnowledgeReviewQueueQuery(
    int PageSize = 50,
    string? ContinuationToken = null) : IQuery<KnowledgeReviewQueuePage>;

public sealed record RecordKnowledgeReviewCommand(
    Guid DocumentId,
    int ExpectedRevision,
    KnowledgeReviewOutcome Outcome,
    string Summary,
    KnowledgeReviewFinding[] Findings,
    MutationContext Context) : ICommand<KnowledgeReviewRecord>;

public enum KnowledgeReviewOutcome
{
    Accurate = 10,
    Updated = 20,
    NeedsFollowUp = 30
}

public sealed record KnowledgeReviewFinding(string Claim, string Assessment, string Evidence);

public sealed record KnowledgeReviewQueuePage(
    KnowledgeReviewQueueItem[] Items,
    long Snapshot,
    string? ContinuationToken);

public sealed record KnowledgeReviewQueueItem(
    Guid Id,
    string Reference,
    string Title,
    int Revision,
    int? LastReviewedRevision,
    DateTimeOffset? LastReviewedAt,
    KnowledgeReviewOutcome? LastOutcome,
    string? LastSummary,
    KnowledgeReviewFinding[] LastFindings,
    bool IsOutdated);

public sealed record KnowledgeReviewRecord(
    Guid Id,
    Guid DocumentId,
    string Reference,
    int ReviewedRevision,
    DateTimeOffset ReviewedAt,
    KnowledgeReviewOutcome Outcome,
    string Summary,
    KnowledgeReviewFinding[] Findings,
    CallerAttribution Attribution);

public sealed record SearchKnowledgeQuery(
    string Text,
    KnowledgeSearchMode Mode = KnowledgeSearchMode.Keyword,
    string? PathPrefix = null,
    string? ConceptType = null,
    KnowledgeLifecycle? Lifecycle = null,
    int PageSize = 10,
    int Page = 1,
    string? ContinuationToken = null) : IQuery<KnowledgeSearchResponse>;

public sealed record GetKnowledgeRelationshipsQuery(
    string Reference,
    KnowledgeRelationshipDirection Direction = KnowledgeRelationshipDirection.Outgoing,
    string? Relation = null,
    int PageSize = 50,
    string? ContinuationToken = null) : IQuery<KnowledgeRelationshipPage>;

public sealed record GetKnowledgeRelationshipHistoryQuery(
    string Reference,
    KnowledgeRelationshipDirection Direction = KnowledgeRelationshipDirection.Both,
    string? Relation = null,
    int PageSize = 50,
    string? ContinuationToken = null) : IQuery<KnowledgeRelationshipHistoryPage>;

public sealed record GetKnowledgeSourceImpactQuery(
    string SourceReference,
    int MaxDepth = 0) : IQuery<KnowledgeSourceImpactResponse>;

public sealed record GetKnowledgePathQuery(
    string FromReference,
    string ToReference,
    KnowledgeRelationshipDirection Direction = KnowledgeRelationshipDirection.Outgoing,
    string? Relation = null,
    int MaxDepth = 5) : IQuery<KnowledgePathResponse>;

public sealed record KnowledgePathResponse(
    string[] References,
    KnowledgeRelationshipReadModel[] Edges,
    int MaxDepth,
    long Snapshot,
    bool IsComplete);

public sealed record GetKnowledgeSharedSourcesQuery(
    string Reference,
    int PageSize = 50,
    string? ContinuationToken = null) : IQuery<KnowledgeSharedSourcePage>;

public sealed record KnowledgeSharedSourcePage(
    KnowledgeSharedSourceReadModel[] Items,
    long Snapshot,
    bool IsComplete,
    string? ContinuationToken);

public sealed record KnowledgeSharedSourceReadModel(
    string SourceReference,
    string RelatedReference,
    string EvidenceReference,
    int EvidenceRevision,
    string Context,
    string? CitationId = null,
    string? Title = null);

public sealed record GetKnowledgeHistoryQuery(string Reference)
    : IQuery<KnowledgeRevisionPage>;

public sealed record CreateKnowledgeConceptCommand(
    string Reference,
    string Markdown,
    string Title,
    string Description,
    string ConceptType,
    string[] Tags,
    KnowledgeSourceLink[] Sources,
    KnowledgeLifecycle Lifecycle,
    MutationContext Context,
    KnowledgeConceptRelationship[]? Relationships = null) : ICommand<KnowledgeDocumentWriteResponse>;

public sealed record UpdateKnowledgeConceptCommand(
    Guid DocumentId,
    int ExpectedRevision,
    string Markdown,
    string Title,
    string Description,
    string ConceptType,
    string[] Tags,
    KnowledgeSourceLink[] Sources,
    KnowledgeLifecycle Lifecycle,
    MutationContext Context) : ICommand<KnowledgeDocumentWriteResponse>;

public sealed record MoveKnowledgeConceptCommand(
    Guid DocumentId,
    int ExpectedRevision,
    string NewReference,
    MutationContext Context) : ICommand<KnowledgeDocumentWriteResponse>;

public sealed record AddKnowledgeConceptRelationshipCommand(
    Guid DocumentId,
    int ExpectedRevision,
    Guid TargetId,
    string Relation,
    MutationContext Context) : ICommand<KnowledgeRelationshipReadModel>;

public sealed record RemoveKnowledgeConceptRelationshipCommand(
    Guid DocumentId,
    int ExpectedRevision,
    Guid TargetId,
    string Relation,
    MutationContext Context) : ICommand<KnowledgeDocumentWriteResponse>;

public sealed record KnowledgeDocumentReadModel(
    Guid Id,
    string Reference,
    KnowledgeDocumentType Kind,
    string Markdown,
    string Title,
    string Description,
    string[] Tags,
    KnowledgeSourceLink[] Sources,
    string? Type,
    KnowledgeLifecycle Lifecycle,
    int Revision,
    string ContentHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    bool IsComplete,
    int FirstLine,
    int LastLine,
    string? ContinuationToken,
    string IndexingState);

public sealed record KnowledgeDocumentSummary(
    Guid Id,
    string Reference,
    KnowledgeDocumentType Kind,
    string Title,
    string Description,
    string? Type,
    KnowledgeLifecycle Lifecycle,
    int Revision,
    string ContentHash,
    string IndexingState);

public sealed record KnowledgeDocumentPage(
    KnowledgeDocumentSummary[] Items,
    long Snapshot,
    string? ContinuationToken);

public sealed record KnowledgeSearchResponse(
    KnowledgeSearchResult[] Results,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    long Snapshot,
    KnowledgeSearchDiagnostics Diagnostics,
    string? ContinuationToken = null);

public sealed record KnowledgeSearchResult(
    string Reference,
    KnowledgeDocumentType Kind,
    string Title,
    string Match,
    int Revision,
    KnowledgeLifecycle Lifecycle,
    string Ownership,
    double? Score,
    KnowledgeSearchMode Mode,
    string[] Sources,
    bool IsComplete,
    string[] Warnings);

public sealed record KnowledgeSearchDiagnostics(
    KnowledgeSearchMode[] ActiveModes,
    int CorpusDocuments,
    int KeywordIndexedDocuments,
    int EmbeddingIndexedDocuments,
    string[] Warnings);

public sealed record KnowledgeRelationshipPage(
    KnowledgeRelationshipReadModel[] Items,
    long Snapshot,
    bool IsComplete,
    string? ContinuationToken);

public sealed record KnowledgeRelationshipHistoryPage(
    KnowledgeRelationshipHistoryReadModel[] Items,
    long Snapshot,
    bool IsComplete,
    string? ContinuationToken);

public sealed record KnowledgeRelationshipHistoryReadModel(
    KnowledgeRelationshipReadModel Relationship,
    DateTimeOffset ArchivedAt);

public sealed record KnowledgeRelationshipReadModel(
    Guid Id,
    string FromReference,
    string ToReference,
    string Relation,
    string Origin,
    string EvidenceReference,
    int EvidenceRevision,
    string? EvidenceLocation,
    string Context,
    string? Anchor,
    string? OriginalTarget,
    bool IsResolved);

public sealed record KnowledgeSourceImpactResponse(
    string SourceReference,
    KnowledgeSourceImpactEvidence[] DirectEvidence,
    KnowledgeSourceImpactCandidate[] DownstreamCandidates,
    int MaxDepth,
    long Snapshot,
    bool IsComplete);

public sealed record KnowledgeSourceImpactEvidence(
    string Reference,
    int Revision,
    KnowledgeSourceLink Source);

public sealed record KnowledgeSourceImpactCandidate(
    string Reference,
    int Depth,
    KnowledgeRelationshipReadModel[] EvidencePath);

public sealed record KnowledgeRevisionPage(KnowledgeRevisionReadModel[] Items);

public sealed record KnowledgeRevisionReadModel(
    int Revision,
    string Reference,
    string ContentHash,
    string Actor,
    DateTimeOffset ChangedAt,
    string Operation,
    CallerAttribution Attribution);

public sealed record KnowledgeDocumentWriteResponse(Guid Id, string Reference, int Revision, string ContentHash);

public sealed record KnowledgeSourceLink(string Resource, string? CitationId = null, string? Title = null);

public sealed record KnowledgeConceptRelationship(Guid TargetId, string Relation);

public enum KnowledgeDocumentType
{
    Concept = 10,
    Index = 20,
    Log = 30,
    Source = 40
}

public enum KnowledgeLifecycle
{
    Draft = 10,
    Stable = 20,
    Deprecated = 30
}

public enum KnowledgeSearchMode
{
    Literal = 10,
    Keyword = 20,
    Semantic = 30,
    Hybrid = 40
}

public enum KnowledgeRelationshipDirection
{
    Outgoing = 10,
    Incoming = 20,
    Both = 30
}
