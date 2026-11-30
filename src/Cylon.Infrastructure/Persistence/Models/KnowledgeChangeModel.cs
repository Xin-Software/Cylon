using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeChangeModel
{
    public long Sequence { get; set; }
    public required string Operation { get; init; }
    public required string Reference { get; init; }
    public int? Revision { get; init; }
    public required string ChangeKind { get; init; }
    public required string ChangedAt { get; init; }
}

internal sealed class KnowledgeChangeModelConfiguration : IEntityTypeConfiguration<KnowledgeChangeModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeChangeModel> builder)
    {
        builder.ToTable("knowledge_changes");
        builder.HasKey(change => change.Sequence);
        builder.Property(change => change.Sequence).HasColumnName("sequence").HasColumnType("INTEGER")
            .ValueGeneratedOnAdd().HasAnnotation("Sqlite:Autoincrement", true);
        builder.Property(change => change.Operation).HasColumnName("operation").HasColumnType("TEXT");
        builder.Property(change => change.Reference).HasColumnName("reference").HasColumnType("TEXT");
        builder.Property(change => change.Revision).HasColumnName("revision").HasColumnType("INTEGER");
        builder.Property(change => change.ChangeKind).HasColumnName("change_kind").HasColumnType("TEXT");
        builder.Property(change => change.ChangedAt).HasColumnName("changed_at").HasColumnType("TEXT");
        builder.HasIndex(change => new { change.Reference, change.Sequence })
            .HasDatabaseName("knowledge_changes_reference");
    }
}
