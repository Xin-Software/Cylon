using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class WorkExecutionModel
{
    public required string Id { get; init; }
    public int Version { get; set; }
    public required string WorkItemId { get; init; }
    public required string ExecutorId { get; init; }
    public int AttemptNumber { get; init; }
    public int Completed { get; set; }
    public required string Payload { get; set; }
}

internal sealed class WorkExecutionModelConfiguration : IEntityTypeConfiguration<WorkExecutionModel>
{
    public void Configure(EntityTypeBuilder<WorkExecutionModel> builder)
    {
        builder.ToTable("work_executions", table =>
            table.HasCheckConstraint("CK_work_executions_completed", "completed IN (0, 1)"));
        builder.HasKey(execution => execution.Id);
        builder.Property(execution => execution.Id).HasColumnName("id").HasColumnType("TEXT").IsRequired();
        builder.Property(execution => execution.Version).HasColumnName("version").HasColumnType("INTEGER")
            .IsRequired().IsConcurrencyToken();
        builder.Property(execution => execution.WorkItemId).HasColumnName("work_item_id")
            .HasColumnType("TEXT").IsRequired();
        builder.Property(execution => execution.ExecutorId).HasColumnName("executor_id")
            .HasColumnType("TEXT").IsRequired();
        builder.Property(execution => execution.AttemptNumber).HasColumnName("attempt_number")
            .HasColumnType("INTEGER").IsRequired();
        builder.Property(execution => execution.Completed).HasColumnName("completed")
            .HasColumnType("INTEGER").IsRequired();
        builder.Property(execution => execution.Payload).HasColumnName("payload").HasColumnType("TEXT")
            .IsRequired().IsConcurrencyToken();
        builder.HasIndex(execution => new { execution.WorkItemId, execution.AttemptNumber }).IsUnique();
        builder.HasOne<WorkItemModel>().WithMany().HasForeignKey(execution => execution.WorkItemId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<WorkActorModel>().WithMany().HasForeignKey(execution => execution.ExecutorId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
