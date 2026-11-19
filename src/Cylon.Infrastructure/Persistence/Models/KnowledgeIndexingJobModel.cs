using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeIndexingJobModel
{
    public required string Id { get; init; }
    public required string DocumentId { get; init; }
    public int Revision { get; init; }
    public required string ContentHash { get; init; }
    public required string State { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public required string RequestedAt { get; init; }
    public string? StartedAt { get; set; }
    public string? CompletedAt { get; set; }
}

internal sealed class KnowledgeIndexingJobModelConfiguration : IEntityTypeConfiguration<KnowledgeIndexingJobModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeIndexingJobModel> builder)
    {
        builder.ToTable("knowledge_indexing_jobs", table =>
            table.HasCheckConstraint("CK_knowledge_indexing_jobs_revision", "revision > 0"));
        builder.HasKey(job => job.Id);
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(job => job.DocumentId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.Property(job => job.Id).HasColumnName("id").HasColumnType("TEXT");
        builder.Property(job => job.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(job => job.Revision).HasColumnName("revision").HasColumnType("INTEGER");
        builder.Property(job => job.ContentHash).HasColumnName("content_hash").HasColumnType("TEXT");
        builder.Property(job => job.State).HasColumnName("state").HasColumnType("TEXT");
        builder.Property(job => job.Attempts).HasColumnName("attempts").HasColumnType("INTEGER")
            .HasDefaultValue(0);
        builder.Property(job => job.Error).HasColumnName("error").HasColumnType("TEXT");
        builder.Property(job => job.RequestedAt).HasColumnName("requested_at").HasColumnType("TEXT");
        builder.Property(job => job.StartedAt).HasColumnName("started_at").HasColumnType("TEXT");
        builder.Property(job => job.CompletedAt).HasColumnName("completed_at").HasColumnType("TEXT");
        builder.HasIndex(job => new { job.State, job.RequestedAt }).HasDatabaseName("knowledge_jobs_state");
    }
}
