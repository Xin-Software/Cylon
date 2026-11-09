using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class WorkReviewModel
{
    public required string Id { get; init; }
    public int Version { get; set; }
    public required string WorkItemId { get; init; }
    public required string ExecutionId { get; init; }
    public required string ExecutorId { get; init; }
    public required string ReviewerId { get; init; }
    public required string Payload { get; set; }
}

internal sealed class WorkReviewModelConfiguration : IEntityTypeConfiguration<WorkReviewModel>
{
    public void Configure(EntityTypeBuilder<WorkReviewModel> builder)
    {
        builder.ToTable("work_reviews", table =>
            table.HasCheckConstraint("CK_work_reviews_version", "version = 1"));
        builder.HasKey(review => review.Id);
        builder.Property(review => review.Id).HasColumnName("id").HasColumnType("TEXT").IsRequired();
        builder.Property(review => review.Version).HasColumnName("version").HasColumnType("INTEGER")
            .IsRequired().IsConcurrencyToken();
        builder.Property(review => review.WorkItemId).HasColumnName("work_item_id").HasColumnType("TEXT").IsRequired();
        builder.Property(review => review.ExecutionId).HasColumnName("execution_id").HasColumnType("TEXT").IsRequired();
        builder.Property(review => review.ExecutorId).HasColumnName("executor_id").HasColumnType("TEXT").IsRequired();
        builder.Property(review => review.ReviewerId).HasColumnName("reviewer_id").HasColumnType("TEXT").IsRequired();
        builder.Property(review => review.Payload).HasColumnName("payload").HasColumnType("TEXT")
            .IsRequired().IsConcurrencyToken();
        builder.HasIndex(review => review.ExecutionId).IsUnique();
        builder.HasOne<WorkItemModel>().WithMany().HasForeignKey(review => review.WorkItemId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<WorkExecutionModel>().WithMany().HasForeignKey(review => review.ExecutionId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<WorkActorModel>().WithMany().HasForeignKey(review => review.ExecutorId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<WorkActorModel>().WithMany().HasForeignKey(review => review.ReviewerId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
