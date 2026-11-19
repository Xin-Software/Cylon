using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeEdgeHistoryModel
{
    public long HistoryId { get; set; }
    public required string EdgeId { get; init; }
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
    public required string ArchivedAt { get; init; }
}

internal sealed class KnowledgeEdgeHistoryModelConfiguration : IEntityTypeConfiguration<KnowledgeEdgeHistoryModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeEdgeHistoryModel> builder)
    {
        builder.ToTable("knowledge_edge_history", table =>
        {
            table.HasCheckConstraint("CK_knowledge_edge_history_evidence_revision", "evidence_revision > 0");
            table.HasCheckConstraint("CK_knowledge_edge_history_resolved", "resolved IN (0, 1)");
        });
        builder.HasKey(edge => edge.HistoryId);
        builder.Property(edge => edge.HistoryId).HasColumnName("history_id").HasColumnType("INTEGER")
            .ValueGeneratedOnAdd().HasAnnotation("Sqlite:Autoincrement", true);
        builder.Property(edge => edge.EdgeId).HasColumnName("edge_id").HasColumnType("TEXT");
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
        builder.Property(edge => edge.ArchivedAt).HasColumnName("archived_at").HasColumnType("TEXT");
        builder.HasIndex(edge => new { edge.EvidenceReference, edge.EvidenceRevision })
            .HasDatabaseName("knowledge_edge_history_evidence");
    }
}
