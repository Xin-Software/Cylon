using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeImportProvenanceModel
{
    public required string SubmissionId { get; init; }
    public required string Reference { get; init; }
    public required string Path { get; init; }
    public required string ContentHash { get; init; }
    public required string BundleRoot { get; init; }
    public required string SubmittedBy { get; init; }
    public required string SubmittedAt { get; init; }
    public string? DocumentId { get; init; }
    public string? ImportedAt { get; init; }
}

internal sealed class KnowledgeImportProvenanceModelConfiguration : IEntityTypeConfiguration<KnowledgeImportProvenanceModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeImportProvenanceModel> builder)
    {
        builder.ToTable("knowledge_import_provenance");
        builder.HasKey(row => new { row.SubmissionId, row.Reference });
        builder.HasOne<KnowledgeImportPreviewModel>().WithMany().HasForeignKey(row => row.SubmissionId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(row => row.DocumentId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(row => row.DocumentId).HasDatabaseName("knowledge_import_provenance_document");
        builder.Property(row => row.SubmissionId).HasColumnName("submission_id").HasColumnType("TEXT");
        builder.Property(row => row.Reference).HasColumnName("reference").HasColumnType("TEXT");
        builder.Property(row => row.Path).HasColumnName("path").HasColumnType("TEXT");
        builder.Property(row => row.ContentHash).HasColumnName("content_hash").HasColumnType("TEXT");
        builder.Property(row => row.BundleRoot).HasColumnName("bundle_root").HasColumnType("TEXT");
        builder.Property(row => row.SubmittedBy).HasColumnName("submitted_by").HasColumnType("TEXT");
        builder.Property(row => row.SubmittedAt).HasColumnName("submitted_at").HasColumnType("TEXT");
        builder.Property(row => row.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(row => row.ImportedAt).HasColumnName("imported_at").HasColumnType("TEXT");
    }
}
