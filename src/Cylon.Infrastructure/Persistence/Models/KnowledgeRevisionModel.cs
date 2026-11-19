using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeRevisionModel
{
    public required string DocumentId { get; init; }
    public int Revision { get; init; }
    public required string Reference { get; init; }
    public required string Markdown { get; init; }
    public required string Metadata { get; init; }
    public required string RawFrontmatter { get; init; }
    public string? ConceptType { get; init; }
    public required string Lifecycle { get; init; }
    public required string ContentHash { get; init; }
    public required string Actor { get; init; }
    public required string ChangedAt { get; init; }
    public required string Operation { get; init; }
}

internal sealed class KnowledgeRevisionModelConfiguration : IEntityTypeConfiguration<KnowledgeRevisionModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeRevisionModel> builder)
    {
        builder.ToTable("knowledge_revisions", table =>
            table.HasCheckConstraint("CK_knowledge_revisions_revision", "revision > 0"));
        builder.HasKey(revision => new { revision.DocumentId, revision.Revision });
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(revision => revision.DocumentId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.Property(revision => revision.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(revision => revision.Revision).HasColumnName("revision").HasColumnType("INTEGER");
        builder.Property(revision => revision.Reference).HasColumnName("reference").HasColumnType("TEXT");
        builder.Property(revision => revision.Markdown).HasColumnName("markdown").HasColumnType("TEXT");
        builder.Property(revision => revision.Metadata).HasColumnName("metadata").HasColumnType("TEXT");
        builder.Property(revision => revision.RawFrontmatter).HasColumnName("raw_frontmatter").HasColumnType("TEXT");
        builder.Property(revision => revision.ConceptType).HasColumnName("concept_type").HasColumnType("TEXT");
        builder.Property(revision => revision.Lifecycle).HasColumnName("lifecycle").HasColumnType("TEXT");
        builder.Property(revision => revision.ContentHash).HasColumnName("content_hash").HasColumnType("TEXT");
        builder.Property(revision => revision.Actor).HasColumnName("actor").HasColumnType("TEXT");
        builder.Property(revision => revision.ChangedAt).HasColumnName("changed_at").HasColumnType("TEXT");
        builder.Property(revision => revision.Operation).HasColumnName("operation").HasColumnType("TEXT");
    }
}
