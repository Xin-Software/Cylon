using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class WorkItemDependencyModel
{
    public required string WorkItemId { get; init; }
    public required string DependencyId { get; init; }
}

internal sealed class WorkItemDependencyModelConfiguration : IEntityTypeConfiguration<WorkItemDependencyModel>
{
    public void Configure(EntityTypeBuilder<WorkItemDependencyModel> builder)
    {
        builder.ToTable("work_item_dependencies");
        builder.HasKey(dependency => new { dependency.WorkItemId, dependency.DependencyId });
        builder.Property(dependency => dependency.WorkItemId).HasColumnName("work_item_id")
            .HasColumnType("TEXT").IsRequired();
        builder.Property(dependency => dependency.DependencyId).HasColumnName("dependency_id")
            .HasColumnType("TEXT").IsRequired();
        builder.HasOne<WorkItemModel>().WithMany().HasForeignKey(dependency => dependency.WorkItemId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<WorkItemModel>().WithMany().HasForeignKey(dependency => dependency.DependencyId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
