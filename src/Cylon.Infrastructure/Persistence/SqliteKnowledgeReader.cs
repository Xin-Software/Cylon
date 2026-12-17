using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cylon.Application;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;
using StoredDocument = Cylon.Infrastructure.Persistence.SqliteKnowledgeRows.StoredDocument;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeReader(SqliteTransaction transaction) : IKnowledgeReader
{
    private const string PathNeighborCollation = "DOTNET_ORDINAL";
    private static readonly JsonSerializerOptions ReviewJsonOptions = new(JsonSerializerDefaults.Web);

    public Task<Result<KnowledgeDocumentReadModel>> GetAsync(
        string reference,
        int? revision = null,
        int? firstLine = null,
        int? lastLine = null,
        string? continuationToken = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(reference))
            return Task.FromResult(Error.Validation("A namespaced knowledge reference is required.")
                .ToFailureResult<KnowledgeDocumentReadModel>());
        if ((firstLine.HasValue && firstLine.Value < 1)
            || (lastLine.HasValue && lastLine.Value < 1)
            || (firstLine.HasValue && lastLine.HasValue && lastLine.Value < firstLine.Value))
            return Task.FromResult(Error.Validation("Knowledge line ranges must be positive and ordered.")
                .ToFailureResult<KnowledgeDocumentReadModel>());

        var current = SqliteKnowledgeRows.ReadDocument(transaction.Context, reference);
        if (current is null)
            return Task.FromResult(Error.NotFound("Knowledge document", reference)
                .ToFailureResult<KnowledgeDocumentReadModel>());

        if (continuationToken is not null)
        {
            if (firstLine.HasValue
                || !TryDecodeDocumentContinuation(
                    continuationToken,
                    out var tokenDocumentId,
                    out var tokenRevision,
                    out var tokenFirstLine))
                return Task.FromResult(Error.Validation("The knowledge range continuation token is invalid.")
                    .ToFailureResult<KnowledgeDocumentReadModel>());
            if (tokenDocumentId != current.Id
                || (revision.HasValue && revision.Value != tokenRevision))
                return Task.FromResult(new ConcurrencyError("The knowledge range continuation does not match this document revision.")
                    .ToFailureResult<KnowledgeDocumentReadModel>());
            revision = tokenRevision;
            firstLine = tokenFirstLine;
        }
        if (firstLine.HasValue && lastLine.HasValue && lastLine.Value < firstLine.Value)
            return Task.FromResult(Error.Validation("Knowledge line ranges must be positive and ordered.")
                .ToFailureResult<KnowledgeDocumentReadModel>());

        var snapshot = revision.HasValue
            ? ReadRevision(current.Id, revision.Value)
            : current;
        if (snapshot is null)
            return Task.FromResult(Error.NotFound("Knowledge revision", $"{reference}@{revision}")
                .ToFailureResult<KnowledgeDocumentReadModel>());

        var allLines = snapshot.Markdown.Split('\n');
        var first = firstLine ?? 1;
        var requestedLast = lastLine ?? (firstLine.HasValue ? first + 199 : allLines.Length);
        if (first > allLines.Length)
            return Task.FromResult(Error.Validation("The requested first line is beyond the document.")
                .ToFailureResult<KnowledgeDocumentReadModel>());
        var last = Math.Min(requestedLast, allLines.Length);
        var complete = first == 1 && last == allLines.Length;
        var markdown = complete
            ? snapshot.Markdown
            : string.Join('\n', allLines.Skip(first - 1).Take(last - first + 1));
        var document = new KnowledgeDocumentReadModel(
            snapshot.Id,
            snapshot.Reference,
            Enum.Parse<KnowledgeDocumentType>(snapshot.Kind, ignoreCase: true),
            markdown,
            snapshot.Title,
            snapshot.Description,
            snapshot.Tags,
            snapshot.Sources,
            snapshot.ConceptType,
            Enum.Parse<KnowledgeLifecycle>(snapshot.Lifecycle, ignoreCase: true),
            snapshot.Revision,
            snapshot.ContentHash,
            snapshot.CreatedAt,
            snapshot.UpdatedAt,
            complete,
            first,
            last,
            complete || last >= allLines.Length
                ? null
                : EncodeDocumentContinuation(snapshot.Id, snapshot.Revision, last + 1),
            snapshot.IndexingState);
        return Task.FromResult(document.ToResult());
    }

    public Task<Result<KnowledgeDocumentPage>> ListAsync(
        string? pathPrefix,
        string? sourcePath,
        string? tag,
        int pageSize,
        string? continuationToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (pageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge page size must be between 1 and 200.")
                .ToFailureResult<KnowledgeDocumentPage>());
        var offset = 0;
        var snapshot = Snapshot();
        if (continuationToken is not null)
        {
            if (!TryDecodeContinuation(continuationToken, out var tokenSnapshot, out offset))
                return Task.FromResult(Error.Validation("The knowledge continuation token is invalid.")
                    .ToFailureResult<KnowledgeDocumentPage>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during enumeration.")
                    .ToFailureResult<KnowledgeDocumentPage>());
        }

        var prefix = string.IsNullOrWhiteSpace(pathPrefix) ? null : pathPrefix;
        var exactSourcePath = string.IsNullOrWhiteSpace(sourcePath) ? null : sourcePath;
        var exactTag = string.IsNullOrWhiteSpace(tag) ? null : tag;
        var documents = transaction.Context.KnowledgeDocuments.AsNoTracking();
        if (prefix is not null)
            documents = documents.Where(document =>
                document.Reference.Substring(0, SqliteDatabaseFunctions.Length(prefix)) == prefix);
        if (exactSourcePath is not null)
            documents = documents.Where(document =>
                transaction.Context.KnowledgeDocumentSources.AsNoTracking().Any(source =>
                    source.DocumentId == document.Id && source.Resource == exactSourcePath));
        if (exactTag is not null)
            documents = documents.Where(document =>
                transaction.Context.KnowledgeDocumentTags.AsNoTracking().Any(documentTag =>
                    documentTag.DocumentId == document.Id && documentTag.Tag == exactTag));
        var rows = (from document in documents
                    join type in transaction.Context.KnowledgeTypes.AsNoTracking()
                        on document.Id equals type.DocumentId into types
                    from type in types.DefaultIfEmpty()
                    orderby EF.Functions.Collate(document.Reference, "BINARY")
                    select new
                    {
                        document.Id,
                        document.Reference,
                        document.Kind,
                        document.Title,
                        document.Description,
                        Type = type == null ? null : type.Type,
                        document.Lifecycle,
                        document.Revision,
                        document.ContentHash,
                        document.EmbeddingState
                    })
            .Skip(offset)
            .Take(pageSize + 1)
            .ToArray();
        var items = rows.Take(pageSize).Select(document => new KnowledgeDocumentSummary(
            Guid.Parse(document.Id),
            document.Reference,
            Enum.Parse<KnowledgeDocumentType>(document.Kind, true),
            document.Title,
            document.Description,
            document.Type,
            Enum.Parse<KnowledgeLifecycle>(document.Lifecycle, true),
            document.Revision,
            document.ContentHash,
            document.EmbeddingState)).ToArray();
        var next = rows.Length > pageSize ? EncodeContinuation(snapshot, offset + items.Length) : null;
        return Task.FromResult(new KnowledgeDocumentPage(items, snapshot, next).ToResult());
    }

    public Task<Result<KnowledgeReviewQueuePage>> ListReviewQueueAsync(
        int pageSize,
        string? continuationToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (pageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge review page size must be between 1 and 200.")
                .ToFailureResult<KnowledgeReviewQueuePage>());

        var snapshot = Snapshot();
        var offset = 0;
        var fingerprint = ReviewQueueFingerprint(pageSize);
        if (continuationToken is not null)
        {
            if (!TryDecodeFingerprintContinuation(continuationToken, out var tokenSnapshot, out offset, out var tokenFingerprint)
                || tokenFingerprint != fingerprint)
                return Task.FromResult(Error.Validation("The knowledge review continuation token is invalid.")
                    .ToFailureResult<KnowledgeReviewQueuePage>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during review queue enumeration.")
                    .ToFailureResult<KnowledgeReviewQueuePage>());
        }

        var context = transaction.Context;
        var latestSequences = context.KnowledgeReviews.AsNoTracking()
            .Where(review => review.ChangeSequence <= snapshot)
            .GroupBy(review => review.DocumentId)
            .Select(group => new
            {
                DocumentId = group.Key,
                ChangeSequence = group.Max(review => review.ChangeSequence)
            });
        var rows = (from document in context.KnowledgeDocuments.AsNoTracking()
                    where document.Kind == KnowledgeDocumentType.Concept.ToString()
                        && document.Owner == "concept"
                    join latest in latestSequences on document.Id equals latest.DocumentId into latestGroup
                    from latest in latestGroup.DefaultIfEmpty()
                    join review in context.KnowledgeReviews.AsNoTracking()
                        on latest.ChangeSequence equals review.ChangeSequence into reviewGroup
                    from review in reviewGroup.DefaultIfEmpty()
                    orderby review == null ? 0
                        : review.ReviewedRevision != document.Revision || review.Outcome == "needsFollowUp" ? 1 : 2,
                        review == null ? null : review.ReviewedAt,
                        EF.Functions.Collate(document.Reference, "BINARY"),
                        EF.Functions.Collate(document.Id, "BINARY")
                    select new
                    {
                        document.Id,
                        document.Reference,
                        document.Title,
                        document.Revision,
                        ReviewId = review == null ? null : review.Id,
                        ReviewedRevision = review == null ? (int?)null : review.ReviewedRevision,
                        ReviewedAt = review == null ? null : review.ReviewedAt,
                        Outcome = review == null ? null : review.Outcome,
                        Summary = review == null ? null : review.Summary,
                        Findings = review == null ? null : review.Findings
                    })
            .Skip(offset)
            .Take(pageSize + 1)
            .ToArray();
        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during review queue enumeration.")
                .ToFailureResult<KnowledgeReviewQueuePage>());

        var items = rows.Take(pageSize).Select(row => new KnowledgeReviewQueueItem(
            Guid.Parse(row.Id),
            row.Reference,
            row.Title,
            row.Revision,
            row.ReviewedRevision,
            row.ReviewedAt is null ? null : DateTimeOffset.Parse(row.ReviewedAt, CultureInfo.InvariantCulture),
            row.Outcome is null ? null : ParseReviewOutcome(row.Outcome),
            row.Summary,
            row.Findings is null ? [] : DeserializeReviewFindings(row.Findings),
            row.ReviewedRevision.HasValue && row.ReviewedRevision.Value != row.Revision)).ToArray();
        var next = rows.Length > pageSize
            ? EncodeFingerprintContinuation(snapshot, offset + items.Length, fingerprint)
            : null;
        return Task.FromResult(new KnowledgeReviewQueuePage(items, snapshot, next).ToResult());
    }

    public Task<Result<KnowledgeSearchResponse>> SearchAsync(
        SearchKnowledgeQuery query,
        float[]? queryVector = null,
        string? embeddingModel = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query.Text))
            return Task.FromResult(Error.Validation("A knowledge search query is required.")
                .ToFailureResult<KnowledgeSearchResponse>());
        if (!Enum.IsDefined(query.Mode) || query.Page is < 1 or > 10000 || query.PageSize is < 1 or > 100)
            return Task.FromResult(Error.Validation("Knowledge search mode or page values are invalid.")
                .ToFailureResult<KnowledgeSearchResponse>());
        var model = embeddingModel ?? string.Empty;
        var fingerprint = SearchFingerprint(query, model);
        var snapshot = Snapshot();
        var offset = 0;
        if (query.ContinuationToken is not null)
        {
            if (!TryDecodeFingerprintContinuation(
                    query.ContinuationToken,
                    out var tokenSnapshot,
                    out offset,
                    out var tokenFingerprint)
                || !string.Equals(tokenFingerprint, fingerprint, StringComparison.Ordinal))
                return Task.FromResult(Error.Validation("The knowledge search continuation token is invalid.")
                    .ToFailureResult<KnowledgeSearchResponse>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during search enumeration.")
                    .ToFailureResult<KnowledgeSearchResponse>());
        }
        else if (query.Page > 1)
        {
            return Task.FromResult(Error.Validation("Later search pages require a snapshot-bound continuation token.")
                .ToFailureResult<KnowledgeSearchResponse>());
        }

        if (query.Mode is KnowledgeSearchMode.Semantic or KnowledgeSearchMode.Hybrid)
        {
            if (queryVector is null || queryVector.Length == 0
                || queryVector.Any(value => !float.IsFinite(value))
                || string.IsNullOrWhiteSpace(embeddingModel))
                return Task.FromResult(Error.Validation("Semantic search requires a valid local query embedding.")
                    .ToFailureResult<KnowledgeSearchResponse>());
            try
            {
                _ = KnowledgeVectorSimilarity.ComputeCosineSimilarity(queryVector, queryVector);
            }
            catch (ArgumentException)
            {
                return Task.FromResult(Error.Validation("The query embedding is invalid.")
                    .ToFailureResult<KnowledgeSearchResponse>());
            }
            return Task.FromResult(SearchWithVectors(query, queryVector, model, fingerprint, snapshot, offset));
        }

        var terms = Regex.Matches(query.Text, @"[\p{L}\p{N}_]+")
            .Select(match => match.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (query.Mode == KnowledgeSearchMode.Keyword && terms.Length == 0)
            return Task.FromResult(Error.Validation("A keyword search requires at least one searchable term.")
                .ToFailureResult<KnowledgeSearchResponse>());

        var ftsQuery = string.Join(" OR ", terms.Select(term => $"\"{term.Replace("\"", "\"\"")}\""));
        var documents = SearchScope(query);
        IQueryable<KnowledgeDocumentModel> matched;
        IQueryable<KnowledgeDocumentModel> ordered;
        if (query.Mode == KnowledgeSearchMode.Literal)
        {
            matched = documents.Where(document =>
                SqliteDatabaseFunctions.Lower(document.Reference).Contains(SqliteDatabaseFunctions.Lower(query.Text))
                || SqliteDatabaseFunctions.Lower(document.Markdown).Contains(SqliteDatabaseFunctions.Lower(query.Text))
                || SqliteDatabaseFunctions.Lower(document.Title).Contains(SqliteDatabaseFunctions.Lower(query.Text))
                || SqliteDatabaseFunctions.Lower(document.Description).Contains(SqliteDatabaseFunctions.Lower(query.Text))
                || transaction.Context.KnowledgeDocumentTags.Any(tag =>
                    tag.DocumentId == document.Id
                    && SqliteDatabaseFunctions.Lower(tag.Tag).Contains(SqliteDatabaseFunctions.Lower(query.Text))));
            ordered = matched.OrderBy(document => EF.Functions.Collate(document.Reference, "BINARY"));
        }
        else
        {
            var matches = from row in transaction.Context.SearchKnowledgeFts(ftsQuery, "bm25()").AsNoTracking()
                          join document in documents on row.DocumentId equals document.Id
                          select new { Document = document, row.Rank };
            matched = matches.Select(row => row.Document);
            ordered = matches.OrderBy(row => row.Rank)
                .ThenBy(row => EF.Functions.Collate(row.Document.Reference, "BINARY"))
                .Select(row => row.Document);
        }
        var count = matched.Count();
        var candidates = ordered.Skip(offset).Take(query.PageSize).ToArray()
            .Select(document => new SearchCandidate(
                Guid.Parse(document.Id), document.Reference,
                Enum.Parse<KnowledgeDocumentType>(document.Kind, true), document.Markdown,
                Enum.Parse<KnowledgeLifecycle>(document.Lifecycle, true), document.Revision,
                document.Owner, document.Title)).ToArray();

        var results = candidates.Select(candidate =>
        {
            var warnings = new List<string>();
            if (candidate.Lifecycle != KnowledgeLifecycle.Stable)
                warnings.Add($"lifecycle:{candidate.Lifecycle.ToString().ToLowerInvariant()}");
            var sourceState = ReadSourceState(candidate.Id);
            if (sourceState is not null && sourceState != "current")
                warnings.Add($"source:{sourceState}");
            return new KnowledgeSearchResult(
                candidate.Reference,
                candidate.Kind,
                candidate.Title,
                FindSnippet(candidate.Markdown, query.Text, terms),
                candidate.Revision,
                candidate.Lifecycle,
                candidate.Owner,
                null,
                query.Mode,
                ReadSources(candidate.Reference),
                IsComplete: false,
                warnings.ToArray());
        }).ToArray();

        var activeModes = new[] { query.Mode };
        var diagnostics = new KnowledgeSearchDiagnostics(
            activeModes,
            transaction.Context.KnowledgeDocuments.Count(),
            transaction.Context.KnowledgeFts.Count(),
            CountCurrentEmbeddings(embeddingModel),
            ReadSearchWarnings());
        var totalPages = count == 0 ? 0 : (count + query.PageSize - 1) / query.PageSize;
        if (Snapshot() != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during search enumeration.")
                    .ToFailureResult<KnowledgeSearchResponse>());
        var next = offset + results.Length < count
                ? EncodeFingerprintContinuation(snapshot, offset + results.Length, fingerprint)
                : null;
        var response = new KnowledgeSearchResponse(
                results, offset / query.PageSize + 1, query.PageSize, count, totalPages, snapshot, diagnostics, next);
        return Task.FromResult(response.ToResult());
    }

    private Result<KnowledgeSearchResponse> SearchWithVectors(
        SearchKnowledgeQuery query,
        float[] queryVector,
        string embeddingModel,
        string fingerprint,
        long snapshot,
        int offset)
    {
        var terms = Regex.Matches(query.Text, @"[\p{L}\p{N}_]+")
            .Select(match => match.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (query.Mode == KnowledgeSearchMode.Hybrid && terms.Length == 0)
            terms = [];

        var embeddings = transaction.Context.KnowledgeEmbeddings.AsNoTracking()
            .Where(embedding => embedding.Model == embeddingModel);
        var candidateRows = from document in SearchScope(query)
                            join embedding in embeddings
                                on new { document.Id, document.Revision, document.ContentHash }
                                equals new { Id = embedding.DocumentId, embedding.Revision, embedding.ContentHash }
                                into matchingEmbeddings
                            from embedding in matchingEmbeddings.DefaultIfEmpty()
                            select new
                            {
                                document.Id, document.Reference, document.Kind, document.Markdown,
                                document.Lifecycle, document.Revision, document.Owner, document.Title,
                                Vector = embedding == null ? null : embedding.Vector,
                                Dimensions = embedding == null ? (int?)null : embedding.Dimensions
                            };
        var candidates = new Dictionary<Guid, VectorCandidate>();
        var semanticRanks = new Dictionary<Guid, (int Rank, double Similarity)>();
        var dimensionMismatches = 0;
        foreach (var row in candidateRows)
        {
            var id = Guid.Parse(row.Id);
            var candidate = new VectorCandidate(
                id, row.Reference, Enum.Parse<KnowledgeDocumentType>(row.Kind, true), row.Markdown,
                Enum.Parse<KnowledgeLifecycle>(row.Lifecycle, true), row.Revision, row.Owner,
                row.Title, row.Vector, row.Dimensions);
            candidates.Add(id, candidate);
            if (candidate.Vector is null)
                continue;
            if (candidate.Dimensions != queryVector.Length
                || candidate.Vector.Length != queryVector.Length * sizeof(float))
            {
                dimensionMismatches++;
                continue;
            }
            var vector = new float[candidate.Dimensions!.Value];
            Buffer.BlockCopy(candidate.Vector, 0, vector, 0, candidate.Vector.Length);
            semanticRanks[id] = (0, KnowledgeVectorSimilarity.ComputeCosineSimilarity(queryVector, vector));
        }

        var orderedSemantic = semanticRanks
            .OrderByDescending(item => item.Value.Similarity)
            .ThenBy(item => candidates[item.Key].Reference, StringComparer.Ordinal)
            .Select((item, index) => (item.Key, item.Value.Similarity, Rank: index + 1))
            .ToArray();
        semanticRanks = orderedSemantic.ToDictionary(
            item => item.Key,
            item => (item.Rank, item.Similarity));

        var keywordRanks = new Dictionary<Guid, int>();
        if (query.Mode == KnowledgeSearchMode.Hybrid && terms.Length > 0)
        {
            var ftsQuery = string.Join(" OR ", terms.Select(term => $"\"{term.Replace("\"", "\"\"")}\""));
            var keywordRows = from row in transaction.Context.SearchKnowledgeFts(ftsQuery, "bm25()").AsNoTracking()
                              join document in SearchScope(query) on row.DocumentId equals document.Id
                              orderby row.Rank, EF.Functions.Collate(document.Reference, "BINARY")
                              select document.Id;
            var rank = 0;
            foreach (var documentId in keywordRows)
            {
                var id = Guid.Parse(documentId);
                if (candidates.ContainsKey(id))
                    keywordRanks[id] = ++rank;
            }
        }

        var ranked = candidates.Keys
            .Where(id => semanticRanks.ContainsKey(id)
                || (query.Mode == KnowledgeSearchMode.Hybrid && keywordRanks.ContainsKey(id)))
            .Select(id =>
            {
                var semantic = semanticRanks.GetValueOrDefault(id);
                var keywordRank = keywordRanks.GetValueOrDefault(id);
                var score = query.Mode == KnowledgeSearchMode.Semantic
                    ? semantic.Similarity
                    : (semantic.Rank == 0 ? 0 : 1d / (60 + semantic.Rank))
                      + (keywordRank == 0 ? 0 : 1d / (60 + keywordRank));
                return (Candidate: candidates[id], Score: score, SemanticRank: semantic.Rank, KeywordRank: keywordRank);
            })
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Candidate.Reference, StringComparer.Ordinal)
            .ToArray();
        var count = ranked.Length;
        var results = ranked.Skip(offset).Take(query.PageSize).Select(item =>
        {
            var candidate = item.Candidate;
            var warnings = new List<string>();
            if (candidate.Lifecycle != KnowledgeLifecycle.Stable)
                warnings.Add($"lifecycle:{candidate.Lifecycle.ToString().ToLowerInvariant()}");
            var sourceState = ReadSourceState(candidate.Id);
            if (sourceState is not null && sourceState != "current")
                warnings.Add($"source:{sourceState}");
            return new KnowledgeSearchResult(
                candidate.Reference,
                candidate.Kind,
                candidate.Title,
                FindSnippet(candidate.Markdown, query.Text, terms),
                candidate.Revision,
                candidate.Lifecycle,
                candidate.Owner,
                item.Score,
                query.Mode,
                ReadSources(candidate.Reference),
                IsComplete: false,
                warnings.ToArray());
        }).ToArray();

        var diagnosticsWarnings = ReadSearchWarnings().ToList();
        if (dimensionMismatches > 0)
            diagnosticsWarnings.Add($"embedding_dimension_mismatch:{dimensionMismatches}");
        var embeddableCandidates = candidates.Values.Count(candidate =>
            candidate.Owner == "source" || candidate.Kind == KnowledgeDocumentType.Concept);
        var indexedCandidates = semanticRanks.Count;
        if (embeddableCandidates > indexedCandidates)
            diagnosticsWarnings.Add($"embedding_coverage:{indexedCandidates}/{embeddableCandidates}");
        var diagnostics = new KnowledgeSearchDiagnostics(
            query.Mode == KnowledgeSearchMode.Hybrid
                ? [KnowledgeSearchMode.Keyword, KnowledgeSearchMode.Semantic]
                : [KnowledgeSearchMode.Semantic],
            transaction.Context.KnowledgeDocuments.Count(),
            transaction.Context.KnowledgeFts.Count(),
            CountCurrentEmbeddings(embeddingModel),
            diagnosticsWarnings.ToArray());
        if (Snapshot() != snapshot)
            return new ConcurrencyError("The knowledge corpus changed during search enumeration.")
                .ToFailureResult<KnowledgeSearchResponse>();
        var totalPages = count == 0 ? 0 : (count + query.PageSize - 1) / query.PageSize;
        var next = offset + results.Length < count
            ? EncodeFingerprintContinuation(snapshot, offset + results.Length, fingerprint)
            : null;
        return new KnowledgeSearchResponse(
            results, offset / query.PageSize + 1, query.PageSize, count, totalPages, snapshot, diagnostics, next).ToResult();
    }

    public Task<Result<KnowledgeRelationshipPage>> GetRelationshipsAsync(
        GetKnowledgeRelationshipsQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.Reference)
            || !Enum.IsDefined(query.Direction)
            || query.PageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge relationship query values are invalid.")
                .ToFailureResult<KnowledgeRelationshipPage>());

        var snapshot = Snapshot();
        var offset = 0;
        if (query.ContinuationToken is not null)
        {
            if (!TryDecodeContinuation(query.ContinuationToken, out var tokenSnapshot, out offset))
                return Task.FromResult(Error.Validation("The knowledge relationship continuation token is invalid.")
                    .ToFailureResult<KnowledgeRelationshipPage>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during relationship enumeration.")
                    .ToFailureResult<KnowledgeRelationshipPage>());
        }

        IQueryable<KnowledgeEdgeModel> edges = transaction.Context.KnowledgeEdges.AsNoTracking();
        edges = query.Direction switch
        {
            KnowledgeRelationshipDirection.Outgoing => edges.Where(edge => edge.FromReference == query.Reference),
            KnowledgeRelationshipDirection.Incoming => edges.Where(edge => edge.ToReference == query.Reference),
            KnowledgeRelationshipDirection.Both => edges.Where(edge =>
                edge.FromReference == query.Reference || edge.ToReference == query.Reference),
            _ => edges
        };
        if (query.Relation is not null)
            edges = edges.Where(edge => edge.Relation == query.Relation);

        var rows = edges
            .OrderBy(edge => EF.Functions.Collate(edge.FromReference, "BINARY"))
            .ThenBy(edge => EF.Functions.Collate(edge.ToReference, "BINARY"))
            .ThenBy(edge => EF.Functions.Collate(edge.Id, "BINARY"))
            .Skip(offset)
            .Take(query.PageSize + 1)
            .ToArray();
        var hasMore = rows.Length > query.PageSize;
        var items = rows.Take(query.PageSize).Select(SqliteKnowledgeRows.ToRelationshipReadModel).ToArray();
        return Task.FromResult(new KnowledgeRelationshipPage(
            items,
            snapshot,
            !hasMore,
            hasMore ? EncodeContinuation(snapshot, offset + items.Length) : null).ToResult());
    }

    public Task<Result<KnowledgeRelationshipHistoryPage>> GetRelationshipHistoryAsync(
        GetKnowledgeRelationshipHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.Reference)
            || !Enum.IsDefined(query.Direction)
            || query.PageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge relationship history query values are invalid.")
                .ToFailureResult<KnowledgeRelationshipHistoryPage>());

        var snapshot = Snapshot();
        var fingerprint = RelationshipHistoryFingerprint(query);
        var offset = 0;
        if (query.ContinuationToken is not null)
        {
            if (!TryDecodeFingerprintContinuation(
                    query.ContinuationToken,
                    out var tokenSnapshot,
                    out offset,
                    out var tokenFingerprint))
                return Task.FromResult(Error.Validation("The knowledge relationship history continuation token is invalid.")
                    .ToFailureResult<KnowledgeRelationshipHistoryPage>());
            if (tokenSnapshot != snapshot
                || !string.Equals(tokenFingerprint, fingerprint, StringComparison.Ordinal))
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during relationship history enumeration.")
                    .ToFailureResult<KnowledgeRelationshipHistoryPage>());
        }

        IQueryable<KnowledgeEdgeHistoryModel> edges = transaction.Context.KnowledgeEdgeHistory.AsNoTracking();
        edges = query.Direction switch
        {
            KnowledgeRelationshipDirection.Outgoing => edges.Where(edge => edge.FromReference == query.Reference),
            KnowledgeRelationshipDirection.Incoming => edges.Where(edge => edge.ToReference == query.Reference),
            KnowledgeRelationshipDirection.Both => edges.Where(edge =>
                edge.FromReference == query.Reference || edge.ToReference == query.Reference),
            _ => edges
        };
        if (query.Relation is not null)
            edges = edges.Where(edge => edge.Relation == query.Relation);
        var rows = edges.OrderByDescending(edge => edge.HistoryId)
            .Skip(offset)
            .Take(query.PageSize + 1)
            .ToArray();
        var hasMore = rows.Length > query.PageSize;
        var items = rows.Take(query.PageSize)
            .Select(edge => new KnowledgeRelationshipHistoryReadModel(
                ToRelationshipReadModel(edge),
                DateTimeOffset.Parse(edge.ArchivedAt, CultureInfo.InvariantCulture)))
            .ToArray();
        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during relationship history enumeration.")
                .ToFailureResult<KnowledgeRelationshipHistoryPage>());

        return Task.FromResult(new KnowledgeRelationshipHistoryPage(
            items,
            snapshot,
            !hasMore,
            hasMore ? EncodeFingerprintContinuation(snapshot, offset + items.Length, fingerprint) : null).ToResult());
    }

    public Task<Result<KnowledgeSourceImpactResponse>> GetSourceImpactAsync(
        GetKnowledgeSourceImpactQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.SourceReference)
            || !query.SourceReference.StartsWith("source:", StringComparison.Ordinal)
            || query.MaxDepth is < 0 or > 8)
            return Task.FromResult(Error.Validation("Knowledge source-impact query values are invalid.")
                .ToFailureResult<KnowledgeSourceImpactResponse>());

        const int maxResults = 500;
        var snapshot = Snapshot();
        var complete = true;
        var directSourcePath = query.SourceReference["source:".Length..];
        var directRows = (
            from source in transaction.Context.KnowledgeDocumentSources.AsNoTracking()
            join document in transaction.Context.KnowledgeDocuments.AsNoTracking()
                on source.DocumentId equals document.Id
            where source.Resource == directSourcePath && document.Kind == "Concept"
            orderby EF.Functions.Collate(document.Reference, "BINARY")
            select new
            {
                document.Reference,
                document.Revision,
                source.Resource,
                source.CitationId,
                source.Title
            })
            .Take(maxResults + 1)
            .ToArray();
        var directEvidence = directRows.Take(maxResults)
            .Select(item => new KnowledgeSourceImpactEvidence(
                item.Reference,
                item.Revision,
                new KnowledgeSourceLink(item.Resource, item.CitationId, item.Title)))
            .ToArray();
        if (directRows.Length > maxResults)
            complete = false;

        var visited = directEvidence.Select(item => item.Reference).ToHashSet(StringComparer.Ordinal);
        var frontier = directEvidence
            .Select(item => item.Reference)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(reference => reference, StringComparer.Ordinal)
            .ToDictionary(reference => reference, _ => Array.Empty<KnowledgeRelationshipReadModel>(),
                StringComparer.Ordinal);
        var candidates = new List<KnowledgeSourceImpactCandidate>();
        for (var depth = 1; depth <= query.MaxDepth && frontier.Count > 0 && complete; depth++)
        {
            var nextFrontier = new Dictionary<string, KnowledgeRelationshipReadModel[]>(StringComparer.Ordinal);
            foreach (var (affectedReference, sourcePath) in frontier.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var incomingEdges = ReadEdgesToTarget(affectedReference, relation: null, maxResults + 1);
                if (incomingEdges.Count > maxResults)
                {
                    incomingEdges.RemoveRange(maxResults, incomingEdges.Count - maxResults);
                    complete = false;
                }
                foreach (var edge in incomingEdges)
                {
                    if (!edge.IsResolved
                        || edge.Relation == "derived_from"
                        || !edge.FromReference.StartsWith("concept:", StringComparison.Ordinal)
                        || !visited.Add(edge.FromReference))
                        continue;

                    var evidencePath = new[] { edge }.Concat(sourcePath).ToArray();
                    candidates.Add(new KnowledgeSourceImpactCandidate(edge.FromReference, depth, evidencePath));
                    nextFrontier.Add(edge.FromReference, evidencePath);
                    if (candidates.Count == maxResults)
                    {
                        complete = false;
                        break;
                    }
                }
                if (!complete)
                    break;
            }
            frontier = nextFrontier;
        }

        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during source-impact enumeration.")
                .ToFailureResult<KnowledgeSourceImpactResponse>());
        return Task.FromResult(new KnowledgeSourceImpactResponse(
            query.SourceReference,
            directEvidence.ToArray(),
            candidates.ToArray(),
            query.MaxDepth,
            snapshot,
            complete).ToResult());
    }

    public Task<Result<KnowledgeRevisionPage>> GetHistoryAsync(
        string reference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(reference))
            return Task.FromResult(Error.Validation("A namespaced knowledge reference is required.")
                .ToFailureResult<KnowledgeRevisionPage>());
        var document = SqliteKnowledgeRows.ReadDocument(transaction.Context, reference);
        if (document is null)
            return Task.FromResult(Error.NotFound("Knowledge document", reference)
                .ToFailureResult<KnowledgeRevisionPage>());

        var documentId = document.Id.ToString("D");
        var revisionAttributions = new Dictionary<int, string?>();
        var attributions = transaction.Context.AuditEntries.AsNoTracking()
            .Where(entry => entry.AggregateType == "KnowledgeDocument" && entry.AggregateId == documentId)
            .OrderBy(entry => entry.Sequence)
            .Select(entry => new { entry.AggregateVersion, entry.Attribution });
        foreach (var attribution in attributions)
            revisionAttributions[attribution.AggregateVersion] = attribution.Attribution;

        var rows = transaction.Context.KnowledgeRevisions.AsNoTracking()
            .Where(revision => revision.DocumentId == documentId)
            .OrderByDescending(revision => revision.Revision)
            .Select(revision => new
            {
                revision.Revision, revision.Reference, revision.ContentHash,
                revision.Actor, revision.ChangedAt, revision.Operation
            }).ToArray();
        var revisions = rows.Select(revision => new KnowledgeRevisionReadModel(
            revision.Revision,
            revision.Reference,
            revision.ContentHash,
            revision.Actor,
            DateTimeOffset.Parse(revision.ChangedAt, CultureInfo.InvariantCulture),
            revision.Operation,
            ReadRevisionAttribution(revisionAttributions.GetValueOrDefault(revision.Revision)))).ToArray();
        return Task.FromResult(new KnowledgeRevisionPage(revisions).ToResult());
    }

    private static Cylon.Application.Contracts.CallerAttribution ReadRevisionAttribution(string? payload)
    {
        var storedAttribution = payload is null
            ? null
            : JsonSerializer.Deserialize<Cylon.Application.Contracts.CallerAttribution>(payload);
        if (storedAttribution is null)
            return ContractMappings.ToContract(CallerAttribution.UnknownLegacy());

        var attribution = ContractMappings.ToDomain(storedAttribution);
        if (!attribution.IsSuccessGetValue(out var domainAttribution))
            throw new InvalidOperationException("The stored knowledge revision attribution is invalid.");

        return ContractMappings.ToContract(domainAttribution);
    }

    public Task<Result<KnowledgePathResponse>> GetPathAsync(
        GetKnowledgePathQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.FromReference)
            || !IsValidReference(query.ToReference)
            || !Enum.IsDefined(query.Direction)
            || query.MaxDepth is < 1 or > 8)
            return Task.FromResult(Error.Validation("Knowledge path query values are invalid.")
                .ToFailureResult<KnowledgePathResponse>());

        ((SqliteConnection)transaction.Context.Database.GetDbConnection())
            .CreateCollation(PathNeighborCollation, StringComparer.Ordinal.Compare);
        var snapshot = Snapshot();
        var visited = new HashSet<string>(StringComparer.Ordinal) { query.FromReference };
        var parents = new Dictionary<string, (string Previous, KnowledgeRelationshipReadModel Edge)>(
            StringComparer.Ordinal);
        var depths = new Dictionary<string, int>(StringComparer.Ordinal) { [query.FromReference] = 0 };
        var queue = new Queue<string>();
        queue.Enqueue(query.FromReference);
        var found = string.Equals(query.FromReference, query.ToReference, StringComparison.Ordinal);
        var reachedDepthLimit = false;
        while (queue.Count > 0 && !found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            var depth = depths[current];
            if (depth >= query.MaxDepth)
            {
                foreach (var (reference, _) in ReadPathNeighbors(current, query, cancellationToken))
                {
                    if (!visited.Contains(reference))
                    {
                        reachedDepthLimit = true;
                        break;
                    }
                }
                continue;
            }

            foreach (var (next, edge) in ReadPathNeighbors(current, query, cancellationToken))
            {
                if (!visited.Add(next))
                    continue;
                parents[next] = (current, edge);
                depths[next] = depth + 1;
                if (string.Equals(next, query.ToReference, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
                queue.Enqueue(next);
            }
        }

        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during path enumeration.")
                .ToFailureResult<KnowledgePathResponse>());

        var pathReferences = new List<string>();
        var pathEdges = new List<KnowledgeRelationshipReadModel>();
        if (found)
        {
            var current = query.ToReference;
            pathReferences.Add(current);
            while (!string.Equals(current, query.FromReference, StringComparison.Ordinal))
            {
                var parent = parents[current];
                pathEdges.Add(parent.Edge);
                current = parent.Previous;
                pathReferences.Add(current);
            }
            pathReferences.Reverse();
            pathEdges.Reverse();
        }
        else
        {
            pathReferences.Add(query.FromReference);
        }

        return Task.FromResult(new KnowledgePathResponse(
            pathReferences.ToArray(),
            pathEdges.ToArray(),
            query.MaxDepth,
            snapshot,
            found || !reachedDepthLimit).ToResult());
    }

    public Task<Result<KnowledgeSharedSourcePage>> GetSharedSourcesAsync(
        GetKnowledgeSharedSourcesQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.Reference) || query.PageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge shared-source query values are invalid.")
                .ToFailureResult<KnowledgeSharedSourcePage>());

        var snapshot = Snapshot();
        var offset = 0;
        if (query.ContinuationToken is not null)
        {
            if (!TryDecodeContinuation(query.ContinuationToken, out var tokenSnapshot, out offset))
                return Task.FromResult(Error.Validation("The shared-source continuation token is invalid.")
                    .ToFailureResult<KnowledgeSharedSourcePage>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during shared-source enumeration.")
                    .ToFailureResult<KnowledgeSharedSourcePage>());
        }

        var rows = (
            from source in transaction.Context.KnowledgeDocumentSources.AsNoTracking()
            join document in transaction.Context.KnowledgeDocuments.AsNoTracking()
                on source.DocumentId equals document.Id
            join sharedSource in transaction.Context.KnowledgeDocumentSources.AsNoTracking()
                on source.Resource equals sharedSource.Resource
            join relatedDocument in transaction.Context.KnowledgeDocuments.AsNoTracking()
                on sharedSource.DocumentId equals relatedDocument.Id
            where document.Reference == query.Reference && relatedDocument.Id != document.Id
            select new
            {
                SourceResource = source.Resource,
                RelatedReference = relatedDocument.Reference,
                EvidenceReference = relatedDocument.Reference,
                EvidenceRevision = relatedDocument.Revision,
                sharedSource.CitationId,
                sharedSource.Title
            })
            .Distinct()
            .OrderBy(item => EF.Functions.Collate(item.SourceResource, "BINARY"))
            .ThenBy(item => EF.Functions.Collate(item.RelatedReference, "BINARY"))
            .ThenBy(item => EF.Functions.Collate(item.EvidenceReference, "BINARY"))
            .Skip(offset)
            .Take(query.PageSize + 1)
            .ToArray();
        var hasMore = rows.Length > query.PageSize;
        var items = rows.Take(query.PageSize)
            .Select(item => new KnowledgeSharedSourceReadModel(
                $"source:{item.SourceResource}",
                item.RelatedReference,
                item.EvidenceReference,
                item.EvidenceRevision,
                "",
                item.CitationId,
                item.Title))
            .ToArray();
        return Task.FromResult(new KnowledgeSharedSourcePage(
            items,
            snapshot,
            !hasMore,
            hasMore ? EncodeContinuation(snapshot, offset + items.Length) : null).ToResult());
    }

    private IQueryable<KnowledgeDocumentModel> SearchScope(SearchKnowledgeQuery query)
    {
        var documents = transaction.Context.KnowledgeDocuments.AsNoTracking();
        if (query.PathPrefix is { } prefix)
            documents = documents.Where(document =>
                document.Reference.Substring(0, SqliteDatabaseFunctions.Length(prefix)) == prefix);
        if (query.ConceptType is { } conceptType)
            documents = documents.Where(document => transaction.Context.KnowledgeTypes
                .Any(type => type.DocumentId == document.Id && type.Type == conceptType));
        if (query.Lifecycle is { } lifecycle)
        {
            var value = lifecycle.ToString();
            documents = documents.Where(document => document.Lifecycle == value);
        }
        return documents;
    }

    private int CountCurrentEmbeddings(string? model)
    {
        var embeddings = transaction.Context.KnowledgeEmbeddings.AsNoTracking();
        if (model is not null)
            embeddings = embeddings.Where(embedding => embedding.Model == model);
        return (from embedding in embeddings
                join document in transaction.Context.KnowledgeDocuments.AsNoTracking()
                    on new { embedding.DocumentId, embedding.Revision, embedding.ContentHash }
                    equals new { DocumentId = document.Id, document.Revision, document.ContentHash }
                select embedding).Count();
    }

    private string[] ReadSources(string reference) =>
        transaction.Context.KnowledgeEdges.AsNoTracking()
            .Where(edge => edge.FromReference == reference && edge.Relation == "derived_from")
            .Select(edge => edge.ToReference).Distinct()
            .OrderBy(value => EF.Functions.Collate(value, "BINARY")).ToArray();

    private string? ReadSourceState(Guid documentId)
    {
        var id = documentId.ToString("D");
        return transaction.Context.KnowledgeSourceDocuments.AsNoTracking()
            .Where(source => source.DocumentId == id)
            .Select(source => source.State)
            .FirstOrDefault();
    }

    private string[] ReadSearchWarnings()
    {
        var warnings = new List<string>();
        var jobs = transaction.Context.KnowledgeIndexingJobs.AsNoTracking();
        var pending = jobs.Count(job => job.State == "pending");
        if (pending > 0)
            warnings.Add($"pending_embeddings:{pending}");
        var processing = jobs.Count(job => job.State == "processing");
        if (processing > 0)
            warnings.Add($"processing_embeddings:{processing}");
        var failed = transaction.Context.KnowledgeDocuments.Count(document => document.EmbeddingState == "failed");
        if (failed > 0)
            warnings.Add($"failed_embeddings:{failed}");
        var unavailableSources = transaction.Context.KnowledgeSourceDocuments.Count(source => source.State != "current");
        if (unavailableSources > 0)
            warnings.Add($"unavailable_sources:{unavailableSources}");
        return warnings.ToArray();
    }

    private static string? Neighbor(
        KnowledgeRelationshipReadModel edge,
        string current,
        KnowledgeRelationshipDirection direction) =>
        direction switch
        {
            KnowledgeRelationshipDirection.Outgoing when edge.FromReference == current => edge.ToReference,
            KnowledgeRelationshipDirection.Incoming when edge.ToReference == current => edge.FromReference,
            KnowledgeRelationshipDirection.Both when edge.FromReference == current => edge.ToReference,
            KnowledgeRelationshipDirection.Both when edge.ToReference == current => edge.FromReference,
            _ => null
        };

    private static string FindSnippet(string markdown, string query, IReadOnlyList<string> terms)
    {
        var index = markdown.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            foreach (var term in terms)
            {
                index = markdown.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (index >= 0)
                    break;
            }
        }
        if (index < 0)
            index = 0;
        var start = Math.Max(0, index - 80);
        var length = Math.Min(240, markdown.Length - start);
        var snippet = markdown.Substring(start, length);
        return (start > 0 ? "…" : string.Empty)
            + snippet
            + (start + length < markdown.Length ? "…" : string.Empty);
    }

    private List<KnowledgeRelationshipReadModel> ReadEdgesToTarget(
        string targetReference,
        string? relation,
        int limit)
    {
        IQueryable<KnowledgeEdgeModel> edges = transaction.Context.KnowledgeEdges.AsNoTracking()
            .Where(edge => edge.ToReference == targetReference);
        if (relation is not null)
            edges = edges.Where(edge => edge.Relation == relation);
        return edges
            .OrderBy(edge => EF.Functions.Collate(edge.FromReference, "BINARY"))
            .ThenBy(edge => EF.Functions.Collate(edge.Id, "BINARY"))
            .Take(limit)
            .ToArray()
            .Select(SqliteKnowledgeRows.ToRelationshipReadModel)
            .ToList();
    }

    private IEnumerable<(string Reference, KnowledgeRelationshipReadModel Edge)> ReadPathNeighbors(
        string reference,
        GetKnowledgePathQuery query,
        CancellationToken cancellationToken)
    {
        const int batchSize = 500;
        var offset = 0;
        string? currentReference = null;
        KnowledgeRelationshipReadModel? selectedEdge = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var edges = ReadPathEdgeBatch(reference, query, offset, batchSize);
            offset += edges.Length;
            foreach (var edge in edges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var neighbor = Neighbor(edge, reference, query.Direction);
                if (neighbor is null)
                    continue;
                if (currentReference is not null
                    && !string.Equals(currentReference, neighbor, StringComparison.Ordinal))
                {
                    yield return (currentReference, selectedEdge!);
                    currentReference = neighbor;
                    selectedEdge = edge;
                }
                else if (currentReference is null)
                {
                    currentReference = neighbor;
                    selectedEdge = edge;
                }
                else if (edge.Id.CompareTo(selectedEdge!.Id) < 0)
                    selectedEdge = edge;
            }

            if (edges.Length < batchSize)
                break;
        }

        if (currentReference is not null)
            yield return (currentReference, selectedEdge!);
    }

    private KnowledgeRelationshipReadModel[] ReadPathEdgeBatch(
        string reference,
        GetKnowledgePathQuery query,
        int offset,
        int batchSize)
    {
        IQueryable<KnowledgeEdgeModel> edges = transaction.Context.KnowledgeEdges.AsNoTracking();
        edges = query.Direction switch
        {
            KnowledgeRelationshipDirection.Outgoing => edges.Where(edge => edge.FromReference == reference),
            KnowledgeRelationshipDirection.Incoming => edges.Where(edge => edge.ToReference == reference),
            KnowledgeRelationshipDirection.Both => edges.Where(edge =>
                edge.FromReference == reference || edge.ToReference == reference),
            _ => edges
        };
        if (query.Relation is not null)
            edges = edges.Where(edge => edge.Relation == query.Relation);

        var ordered = query.Direction switch
        {
            KnowledgeRelationshipDirection.Outgoing => edges
                .OrderBy(edge => EF.Functions.Collate(edge.ToReference, PathNeighborCollation)),
            KnowledgeRelationshipDirection.Incoming => edges
                .OrderBy(edge => EF.Functions.Collate(edge.FromReference, PathNeighborCollation)),
            KnowledgeRelationshipDirection.Both => edges.OrderBy(edge => EF.Functions.Collate(
                edge.FromReference == reference ? edge.ToReference : edge.FromReference,
                PathNeighborCollation)),
            _ => edges.OrderBy(edge => EF.Functions.Collate(edge.ToReference, PathNeighborCollation))
        };
        return ordered
            .ThenBy(edge => EF.Functions.Collate(edge.Id, "BINARY"))
            .Skip(offset)
            .Take(batchSize)
            .ToArray()
            .Select(SqliteKnowledgeRows.ToRelationshipReadModel)
            .ToArray();
    }

    private static KnowledgeRelationshipReadModel ToRelationshipReadModel(KnowledgeEdgeHistoryModel edge) =>
        new(
            Guid.Parse(edge.EdgeId),
            edge.FromReference,
            edge.ToReference,
            edge.Relation,
            edge.Origin,
            edge.EvidenceReference,
            edge.EvidenceRevision,
            edge.EvidenceLocation,
            edge.Context,
            edge.Anchor,
            edge.OriginalTarget,
            edge.Resolved);

    private StoredDocument? ReadRevision(Guid id, int revision)
    {
        var documentId = id.ToString("D");
        var row = (from item in transaction.Context.KnowledgeRevisions.AsNoTracking()
                   join document in transaction.Context.KnowledgeDocuments.AsNoTracking()
                       on item.DocumentId equals document.Id
                   where item.DocumentId == documentId && item.Revision == revision
                   select new { Item = item, Document = document }).FirstOrDefault();
        if (row is null)
            return null;
        var tags = transaction.Context.KnowledgeRevisionTags.AsNoTracking()
            .Where(item => item.DocumentId == documentId && item.Revision == revision)
            .OrderBy(item => item.Position)
            .Select(item => item.Tag)
            .ToArray();
        var sources = transaction.Context.KnowledgeRevisionSources.AsNoTracking()
            .Where(item => item.DocumentId == documentId && item.Revision == revision)
            .OrderBy(item => item.Position)
            .Select(item => new { item.Resource, item.CitationId, item.Title })
            .ToArray()
            .Select(item => new KnowledgeSourceLink(item.Resource, item.CitationId, item.Title))
            .ToArray();
        return new StoredDocument(
            Guid.Parse(row.Document.Id),
            row.Item.Reference,
            row.Document.Kind,
            row.Item.Markdown,
            row.Item.Title,
            row.Item.Description,
            tags,
            sources,
            row.Item.Type,
            row.Item.Lifecycle,
            row.Item.Revision,
            row.Item.ContentHash,
            DateTimeOffset.Parse(row.Document.CreatedAt, CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(row.Item.ChangedAt, CultureInfo.InvariantCulture),
            row.Document.EmbeddingState);
    }

    private bool IsValidReference(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return false;
        if (reference.StartsWith("source:", StringComparison.Ordinal))
            return KnowledgeReference.RepositorySource(reference["source:".Length..]).IsSuccess;
        if (!reference.StartsWith("concept:", StringComparison.Ordinal))
            return false;
        var value = reference["concept:".Length..];
        return KnowledgeReference.Concept(value).IsSuccess
            || KnowledgeReference.Index(value).IsSuccess
            || KnowledgeReference.Log(value).IsSuccess;
    }

    private long Snapshot() => KnowledgeChangeSnapshots.ReadBrowse(transaction.Context);

    private static string EncodeContinuation(long snapshot, int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{snapshot}:{offset}"));

    private static string EncodeDocumentContinuation(Guid documentId, int revision, int nextLine) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{documentId:N}:{revision}:{nextLine}"));

    private static string EncodeFingerprintContinuation(long snapshot, int offset, string fingerprint) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{snapshot}:{offset}:{fingerprint}"));

    private static string ReviewQueueFingerprint(int pageSize) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"knowledge-review-queue:v1:{pageSize}")));

    private static KnowledgeReviewOutcome ParseReviewOutcome(string outcome) => outcome switch
    {
        "accurate" => KnowledgeReviewOutcome.Accurate,
        "updated" => KnowledgeReviewOutcome.Updated,
        "needsFollowUp" => KnowledgeReviewOutcome.NeedsFollowUp,
        _ => throw new InvalidOperationException($"Unknown knowledge review outcome: {outcome}.")
    };

    private static KnowledgeReviewFinding[] DeserializeReviewFindings(string findings) =>
        JsonSerializer.Deserialize<KnowledgeReviewFinding[]>(findings, ReviewJsonOptions) ?? [];

    private static string SearchFingerprint(SearchKnowledgeQuery query, string model)
    {
        var input = JsonSerializer.Serialize(new
        {
            query.Text,
            query.Mode,
            query.PathPrefix,
            query.ConceptType,
            query.Lifecycle,
            query.PageSize,
            Model = model
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    private static string RelationshipHistoryFingerprint(GetKnowledgeRelationshipHistoryQuery query)
    {
        var input = JsonSerializer.Serialize(new
        {
            query.Reference,
            query.Direction,
            query.Relation,
            query.PageSize
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    private static bool TryDecodeFingerprintContinuation(
        string token,
        out long snapshot,
        out int offset,
        out string fingerprint)
    {
        snapshot = 0;
        offset = 0;
        fingerprint = string.Empty;
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(token)).Split(':');
            if (parts.Length != 3
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out snapshot)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out offset)
                || snapshot < 0
                || offset <= 0
                || parts[2].Length != 64
                || !parts[2].All(Uri.IsHexDigit))
                return false;
            fingerprint = parts[2];
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryDecodeContinuation(string token, out long snapshot, out int offset)
    {
        snapshot = 0;
        offset = 0;
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(token)).Split(':');
            return parts.Length == 2
                && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out snapshot)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out offset)
                && snapshot >= 0
                && offset >= 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryDecodeDocumentContinuation(
        string token,
        out Guid documentId,
        out int revision,
        out int nextLine)
    {
        documentId = Guid.Empty;
        revision = 0;
        nextLine = 0;
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(token)).Split(':');
            return parts.Length == 3
                && Guid.TryParseExact(parts[0], "N", out documentId)
                && documentId != Guid.Empty
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out revision)
                && revision > 0
                && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out nextLine)
                && nextLine > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private sealed record SearchCandidate(
        Guid Id,
        string Reference,
        KnowledgeDocumentType Kind,
        string Markdown,
        KnowledgeLifecycle Lifecycle,
        int Revision,
        string Owner,
        string Title);

    private sealed record VectorCandidate(
        Guid Id,
        string Reference,
        KnowledgeDocumentType Kind,
        string Markdown,
        KnowledgeLifecycle Lifecycle,
        int Revision,
        string Owner,
        string Title,
        byte[]? Vector,
        int? Dimensions);
}
