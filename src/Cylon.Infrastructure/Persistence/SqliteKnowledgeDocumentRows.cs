using System.Globalization;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeDocumentRows(SqliteTransaction transaction)
{
    internal void InsertDocument(KnowledgeDocumentModel document)
    {
        var context = transaction.Context;
        context.KnowledgeDocuments.Add(document);
        context.SaveChanges();
    }

    internal void ReplaceCurrentFields(KnowledgeDocumentModel document)
    {
        var context = transaction.Context;
        var documentId = document.Id;
        context.KnowledgeTypes.Where(item => item.DocumentId == documentId).ExecuteDelete();
        context.KnowledgeDocumentTags.Where(item => item.DocumentId == documentId).ExecuteDelete();
        context.KnowledgeDocumentSources.Where(item => item.DocumentId == documentId).ExecuteDelete();

        if (document.ConceptType is { } type)
            context.KnowledgeTypes.Add(new KnowledgeTypeModel { DocumentId = documentId, Type = type });

        for (var position = 0; position < document.Tags.Length; position++)
        {
            var tag = document.Tags[position];
            context.Database.ExecuteSqlInterpolated(
                $"INSERT OR IGNORE INTO knowledge_tags(tag) VALUES ({tag})");
            context.KnowledgeDocumentTags.Add(new KnowledgeDocumentTagModel
            {
                DocumentId = documentId,
                Tag = tag,
                Position = position
            });
        }

        for (var position = 0; position < document.Sources.Length; position++)
        {
            var source = document.Sources[position];
            context.Database.ExecuteSqlInterpolated(
                $"INSERT OR IGNORE INTO knowledge_sources(resource) VALUES ({source.Resource})");
            context.KnowledgeDocumentSources.Add(new KnowledgeDocumentSourceModel
            {
                DocumentId = documentId,
                Resource = source.Resource,
                CitationId = source.CitationId,
                Title = source.Title,
                Position = position
            });
        }
        context.SaveChanges();
    }

    internal void InsertRevision(
        KnowledgeDocumentModel document,
        string actor,
        DateTimeOffset changedAt,
        string operation)
    {
        transaction.Context.KnowledgeRevisions.Add(new KnowledgeRevisionModel
        {
            DocumentId = document.Id,
            Revision = document.Revision,
            Reference = document.Reference,
            Markdown = document.Markdown,
            Title = document.Title,
            Description = document.Description,
            Type = document.ConceptType,
            Lifecycle = document.Lifecycle,
            ContentHash = document.ContentHash,
            Actor = actor,
            ChangedAt = Format(changedAt),
            Operation = operation
        });
        transaction.Context.SaveChanges();
        transaction.Context.KnowledgeRevisionTags.AddRange(document.Tags.Select((tag, position) =>
            new KnowledgeRevisionTagModel
            {
                DocumentId = document.Id,
                Revision = document.Revision,
                Tag = tag,
                Position = position
            }));
        transaction.Context.KnowledgeRevisionSources.AddRange(document.Sources.Select((source, position) =>
            new KnowledgeRevisionSourceModel
            {
                DocumentId = document.Id,
                Revision = document.Revision,
                Resource = source.Resource,
                CitationId = source.CitationId,
                Title = source.Title,
                Position = position
            }));
        transaction.Context.SaveChanges();
    }

    internal static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
    internal static string? FormatOrNull(DateTimeOffset? value) => value.HasValue ? Format(value.Value) : null;
}
