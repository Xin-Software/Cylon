using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeEmbeddingModel
{
    public required string DocumentId { get; init; }
    public int Revision { get; init; }
    public required string Model { get; init; }
    public int Dimensions { get; set; }
    public required byte[] Vector { get; set; }
    public required string ContentHash { get; set; }
    public required string CreatedAt { get; set; }
}

internal sealed class KnowledgeEmbeddingModelConfiguration : IEntityTypeConfiguration<KnowledgeEmbeddingModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeEmbeddingModel> builder)
    {
        builder.ToTable("knowledge_embeddings", table =>
        {
            table.HasCheckConstraint("CK_knowledge_embeddings_revision", "revision > 0");
            table.HasCheckConstraint("CK_knowledge_embeddings_dimensions", "dimensions > 0");
        });
        builder.HasKey(embedding => new { embedding.DocumentId, embedding.Revision, embedding.Model });
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(embedding => embedding.DocumentId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.Property(embedding => embedding.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(embedding => embedding.Revision).HasColumnName("revision").HasColumnType("INTEGER");
        builder.Property(embedding => embedding.Model).HasColumnName("model").HasColumnType("TEXT");
        builder.Property(embedding => embedding.Dimensions).HasColumnName("dimensions").HasColumnType("INTEGER");
        builder.Property(embedding => embedding.Vector).HasColumnName("vector").HasColumnType("BLOB");
        builder.Property(embedding => embedding.ContentHash).HasColumnName("content_hash").HasColumnType("TEXT");
        builder.Property(embedding => embedding.CreatedAt).HasColumnName("created_at").HasColumnType("TEXT");
    }
}
