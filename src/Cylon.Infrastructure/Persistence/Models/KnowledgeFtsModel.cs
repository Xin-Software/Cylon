using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeFtsModel
{
    public long RowId { get; set; }
    public required string DocumentId { get; set; }
    public required string Reference { get; set; }
    public required string Title { get; set; }
    public required string Description { get; set; }
    public required string Tags { get; set; }
    public required string Content { get; set; }
    public required string Metadata { get; set; }
    public double Rank { get; private set; }
}

internal sealed class KnowledgeFtsModelConfiguration : IEntityTypeConfiguration<KnowledgeFtsModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeFtsModel> builder)
    {
        builder.ToTable("knowledge_documents_fts", table => table.UseSqlReturningClause(false));
        builder.HasKey(row => row.RowId);
        builder.Property(row => row.RowId).HasColumnName("rowid").ValueGeneratedOnAdd();
        builder.Property(row => row.DocumentId).HasColumnName("document_id");
        builder.Property(row => row.Reference).HasColumnName("reference");
        builder.Property(row => row.Title).HasColumnName("title");
        builder.Property(row => row.Description).HasColumnName("description");
        builder.Property(row => row.Tags).HasColumnName("tags");
        builder.Property(row => row.Content).HasColumnName("content");
        builder.Property(row => row.Metadata).HasColumnName("metadata");
        var rank = builder.Property(row => row.Rank).HasColumnName("rank").ValueGeneratedNever();
        rank.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        rank.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
    }
}
