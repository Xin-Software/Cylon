using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeSourceDocumentModel
{
    public required string DocumentId { get; init; }
    public required string SourcePath { get; init; }
    public required string SourceHash { get; init; }
    public required string RefreshedAt { get; init; }
    public required string State { get; init; }
}

internal sealed class KnowledgeSourceDocumentModelConfiguration : IEntityTypeConfiguration<KnowledgeSourceDocumentModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeSourceDocumentModel> builder)
    {
        builder.ToTable("knowledge_source_documents");
        builder.HasKey(source => source.DocumentId);
        builder.HasIndex(source => source.SourcePath).IsUnique();
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(source => source.DocumentId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.Property(source => source.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(source => source.SourcePath).HasColumnName("source_path").HasColumnType("TEXT");
        builder.Property(source => source.SourceHash).HasColumnName("source_hash").HasColumnType("TEXT");
        builder.Property(source => source.RefreshedAt).HasColumnName("refreshed_at").HasColumnType("TEXT");
        builder.Property(source => source.State).HasColumnName("state").HasColumnType("TEXT");
    }
}
