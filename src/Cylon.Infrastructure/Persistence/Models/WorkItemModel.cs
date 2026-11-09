using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class WorkItemModel
{
    public required string Id { get; init; }
    public int Version { get; set; }
    public required string Payload { get; set; }
}

internal sealed class WorkItemModelConfiguration : IEntityTypeConfiguration<WorkItemModel>
{
    public void Configure(EntityTypeBuilder<WorkItemModel> builder)
    {
        builder.ToTable("work_items");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasColumnName("id").HasColumnType("TEXT").IsRequired();
        builder.Property(item => item.Version).HasColumnName("version").HasColumnType("INTEGER")
            .IsRequired().IsConcurrencyToken();
        builder.Property(item => item.Payload).HasColumnName("payload").HasColumnType("TEXT")
            .IsRequired().IsConcurrencyToken();
    }
}
