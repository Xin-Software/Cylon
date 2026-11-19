using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeDocumentModel
{
    public required string Id { get; init; }
    public required string Reference { get; init; }
    public required string Kind { get; init; }
    public required string Markdown { get; init; }
    public required string Metadata { get; init; }
    public required string RawFrontmatter { get; init; }
    public string? ConceptType { get; init; }
    public required string Lifecycle { get; init; }
    public int Revision { get; init; }
    public required string CreatedAt { get; init; }
    public string? UpdatedAt { get; init; }
    public required string ContentHash { get; init; }
    public required string Owner { get; init; }
    public required string EmbeddingState { get; init; }
}

internal sealed class KnowledgeDocumentModelConfiguration : IEntityTypeConfiguration<KnowledgeDocumentModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeDocumentModel> builder)
    {
        builder.ToTable("knowledge_documents", table =>
        {
            table.HasCheckConstraint("CK_knowledge_documents_revision", "revision > 0");
            table.HasCheckConstraint("CK_knowledge_documents_owner", "owner IN ('concept', 'source')");
        });
        builder.HasKey(document => document.Id);
        builder.HasIndex(document => document.Reference).IsUnique();
        builder.Property(document => document.Id).HasColumnName("id").HasColumnType("TEXT");
        builder.Property(document => document.Reference).HasColumnName("reference").HasColumnType("TEXT");
        builder.Property(document => document.Kind).HasColumnName("kind").HasColumnType("TEXT");
        builder.Property(document => document.Markdown).HasColumnName("markdown").HasColumnType("TEXT");
        builder.Property(document => document.Metadata).HasColumnName("metadata").HasColumnType("TEXT");
        builder.Property(document => document.RawFrontmatter).HasColumnName("raw_frontmatter").HasColumnType("TEXT");
        builder.Property(document => document.ConceptType).HasColumnName("concept_type").HasColumnType("TEXT");
        builder.Property(document => document.Lifecycle).HasColumnName("lifecycle").HasColumnType("TEXT");
        builder.Property(document => document.Revision).HasColumnName("revision").HasColumnType("INTEGER");
        builder.Property(document => document.CreatedAt).HasColumnName("created_at").HasColumnType("TEXT");
        builder.Property(document => document.UpdatedAt).HasColumnName("updated_at").HasColumnType("TEXT");
        builder.Property(document => document.ContentHash).HasColumnName("content_hash").HasColumnType("TEXT");
        builder.Property(document => document.Owner).HasColumnName("owner").HasColumnType("TEXT");
        builder.Property(document => document.EmbeddingState).HasColumnName("embedding_state").HasColumnType("TEXT");
    }
}
