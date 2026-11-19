using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeEdgeModel
{
    public required string Id { get; init; }
    public required string FromReference { get; init; }
    public required string ToReference { get; init; }
    public required string Relation { get; init; }
    public required string Origin { get; init; }
    public required string EvidenceReference { get; init; }
    public int EvidenceRevision { get; init; }
    public string? EvidenceLocation { get; init; }
    public required string Context { get; init; }
    public string? Anchor { get; init; }
    public string? OriginalTarget { get; init; }
    public bool Resolved { get; init; }
    public required string CreatedAt { get; init; }
}

internal sealed class KnowledgeEdgeModelConfiguration : IEntityTypeConfiguration<KnowledgeEdgeModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeEdgeModel> builder)
    {
        builder.ToTable("knowledge_edges", table =>
        {
            table.HasCheckConstraint("CK_knowledge_edges_evidence_revision", "evidence_revision > 0");
            table.HasCheckConstraint("CK_knowledge_edges_resolved", "resolved IN (0, 1)");
        });
        builder.HasKey(edge => edge.Id);
        builder.Property(edge => edge.Id).HasColumnName("id").HasColumnType("TEXT");
        builder.Property(edge => edge.FromReference).HasColumnName("from_ref").HasColumnType("TEXT");
        builder.Property(edge => edge.ToReference).HasColumnName("to_ref").HasColumnType("TEXT");
        builder.Property(edge => edge.Relation).HasColumnName("relation").HasColumnType("TEXT");
        builder.Property(edge => edge.Origin).HasColumnName("origin").HasColumnType("TEXT");
        builder.Property(edge => edge.EvidenceReference).HasColumnName("evidence_ref").HasColumnType("TEXT");
        builder.Property(edge => edge.EvidenceRevision).HasColumnName("evidence_revision").HasColumnType("INTEGER");
        builder.Property(edge => edge.EvidenceLocation).HasColumnName("evidence_location").HasColumnType("TEXT");
        builder.Property(edge => edge.Context).HasColumnName("context").HasColumnType("TEXT");
        builder.Property(edge => edge.Anchor).HasColumnName("anchor").HasColumnType("TEXT");
        builder.Property(edge => edge.OriginalTarget).HasColumnName("original_target").HasColumnType("TEXT");
        builder.Property(edge => edge.Resolved).HasColumnName("resolved").HasColumnType("INTEGER");
        builder.Property(edge => edge.CreatedAt).HasColumnName("created_at").HasColumnType("TEXT");
        builder.Property<long>("RowId").HasColumnName("rowid").ValueGeneratedOnAdd();
        builder.HasIndex(edge => new { edge.FromReference, edge.Relation }).HasDatabaseName("knowledge_edges_from");
        builder.HasIndex(edge => new { edge.ToReference, edge.Relation }).HasDatabaseName("knowledge_edges_to");
    }
}
