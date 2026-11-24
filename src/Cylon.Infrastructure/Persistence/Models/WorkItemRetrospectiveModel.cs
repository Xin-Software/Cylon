using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class WorkItemRetrospectiveModel
{
    public required string WorkItemId { get; init; }
    public required string Payload { get; set; }
}

internal sealed class WorkItemRetrospectiveModelConfiguration : IEntityTypeConfiguration<WorkItemRetrospectiveModel>
{
    public void Configure(EntityTypeBuilder<WorkItemRetrospectiveModel> builder)
    {
        builder.ToTable("work_item_retrospectives");
        builder.HasKey(record => record.WorkItemId);
        builder.Property(record => record.WorkItemId).HasColumnName("work_item_id").HasColumnType("TEXT");
        builder.Property(record => record.Payload).HasColumnName("payload").HasColumnType("TEXT").IsRequired();
        builder.HasOne<WorkItemModel>().WithMany().HasForeignKey(record => record.WorkItemId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
