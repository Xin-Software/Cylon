using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeReviewModel
{
    public long ChangeSequence { get; init; }
    public required string Id { get; init; }
    public required string DocumentId { get; init; }
    public int ReviewedRevision { get; init; }
    public required string ReviewedAt { get; init; }
    public required string Outcome { get; init; }
    public required string Summary { get; init; }
    public required string Findings { get; init; }
    public required string AttributionKind { get; init; }
    public string? AttributionLabel { get; init; }
}

internal sealed class KnowledgeReviewModelConfiguration : IEntityTypeConfiguration<KnowledgeReviewModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeReviewModel> builder)
    {
        builder.ToTable("knowledge_reviews");
        builder.HasKey(review => review.ChangeSequence);
        builder.Property(review => review.ChangeSequence).HasColumnName("change_sequence").HasColumnType("INTEGER");
        builder.Property(review => review.Id).HasColumnName("id").HasColumnType("TEXT");
        builder.Property(review => review.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(review => review.ReviewedRevision).HasColumnName("reviewed_revision").HasColumnType("INTEGER");
        builder.Property(review => review.ReviewedAt).HasColumnName("reviewed_at").HasColumnType("TEXT");
        builder.Property(review => review.Outcome).HasColumnName("outcome").HasColumnType("TEXT");
        builder.Property(review => review.Summary).HasColumnName("summary").HasColumnType("TEXT");
        builder.Property(review => review.Findings).HasColumnName("findings").HasColumnType("TEXT");
        builder.Property(review => review.AttributionKind).HasColumnName("attribution_kind").HasColumnType("TEXT");
        builder.Property(review => review.AttributionLabel).HasColumnName("attribution_label").HasColumnType("TEXT");
        builder.HasIndex(review => new { review.DocumentId, review.ChangeSequence })
            .HasDatabaseName("knowledge_reviews_document_sequence");
    }
}
