using Xin.Libs.Framework;

namespace Cylon.Application.Contracts.Knowledge;

public sealed record PreviewKnowledgeImportCommand(KnowledgeBundleSubmission Submission, MutationContext Context)
    : ICommand<KnowledgeImportPreview>, IOutsideUnitOfWorkCommand;

public sealed record GetKnowledgeImportCommand(Guid SubmissionId)
    : ICommand<KnowledgeImportPreview>, IOutsideUnitOfWorkCommand;

public sealed record ApplyKnowledgeImportCommand(Guid SubmissionId, MutationContext Context)
    : ICommand<KnowledgeImportPreview>, IOutsideUnitOfWorkCommand;

public sealed record KnowledgeBundleDocument(string Path, string Content);

public sealed record KnowledgeBundleSubmission(
    Guid SubmissionId,
    string BundleRoot,
    KnowledgeBundleDocument[] Documents);

public sealed record KnowledgeImportDocumentDecision(string Reference, string Disposition);

public sealed record KnowledgeImportWarning(
    string FromReference,
    string ToReference,
    string? Location,
    string? OriginalTarget);

public sealed record KnowledgeImportPreview(
    Guid SubmissionId,
    string Fingerprint,
    string BundleRoot,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    KnowledgeImportDocumentDecision[] Documents,
    KnowledgeImportWarning[] Warnings,
    KnowledgeImportResponse? Outcome = null);
