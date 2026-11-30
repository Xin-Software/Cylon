using System.Globalization;
using System.Text.Json;
using Cylon.Application;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeReviewStore(SqliteTransaction transaction) : IKnowledgeReviewStore
{
    private static readonly JsonSerializerOptions ReviewJsonOptions = new(JsonSerializerDefaults.Web);

    public Task<Result<KnowledgeReviewRecord>> RecordReviewAsync(
        RecordKnowledgeReviewCommand command,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("Knowledge reviews require an active unit of work.")
                .ToFailureResult<KnowledgeReviewRecord>());
        var documentId = command.DocumentId.ToString("D");
        var guardedRows = transaction.Context.KnowledgeDocuments
            .Where(item => item.Id == documentId
                && item.Kind == KnowledgeDocumentType.Concept.ToString()
                && item.Owner == "concept"
                && item.Revision == command.ExpectedRevision)
            .ExecuteUpdate(update => update.SetProperty(item => item.Revision, item => item.Revision));
        if (guardedRows != 1)
        {
            var exists = transaction.Context.KnowledgeDocuments.AsNoTracking()
                .Any(item => item.Id == documentId
                    && item.Kind == KnowledgeDocumentType.Concept.ToString()
                    && item.Owner == "concept");
            if (!exists)
                return Task.FromResult(Error.NotFound("Knowledge concept", command.DocumentId.ToString("D"))
                    .ToFailureResult<KnowledgeReviewRecord>());
            return Task.FromResult(new ConcurrencyError(
                    $"Knowledge document revision {command.ExpectedRevision} is no longer current.")
                .ToFailureResult<KnowledgeReviewRecord>());
        }
        var document = transaction.Context.KnowledgeDocuments.AsNoTracking()
            .FirstOrDefault(item => item.Id == documentId);
        if (document is null)
            return Task.FromResult(Error.NotFound("Knowledge concept", command.DocumentId.ToString("D"))
                .ToFailureResult<KnowledgeReviewRecord>());

        var attribution = command.Context.Attribution!;
        var outcome = FormatReviewOutcome(command.Outcome);
        var changeSequence = SqliteKnowledgeRows.AddChange(
            transaction.Context, "reviewed", document.Reference, document.Revision, "review", command.Context.Now);
        var review = new KnowledgeReviewModel
        {
            ChangeSequence = changeSequence,
            Id = GuidFactory.New().ToString("D"),
            DocumentId = documentId,
            ReviewedRevision = document.Revision,
            ReviewedAt = Format(command.Context.Now),
            Outcome = outcome,
            Summary = command.Summary,
            Findings = JsonSerializer.Serialize(command.Findings, ReviewJsonOptions),
            AttributionKind = attribution.Kind.ToString().ToLowerInvariant(),
            AttributionLabel = attribution.Label
        };
        transaction.Context.KnowledgeReviews.Add(review);
        transaction.Context.SaveChanges();
        return Task.FromResult(new KnowledgeReviewRecord(
            Guid.Parse(review.Id),
            command.DocumentId,
            document.Reference,
            review.ReviewedRevision,
            command.Context.Now,
            command.Outcome,
            review.Summary,
            command.Findings,
            attribution).ToResult());
    }

    private static string FormatReviewOutcome(KnowledgeReviewOutcome outcome) => outcome switch
    {
        KnowledgeReviewOutcome.Accurate => "accurate",
        KnowledgeReviewOutcome.Updated => "updated",
        KnowledgeReviewOutcome.NeedsFollowUp => "needsFollowUp",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
}
