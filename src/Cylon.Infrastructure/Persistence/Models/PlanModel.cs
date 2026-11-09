using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class PlanModel
{
    public required string Id { get; init; }
    public int Version { get; set; }
    public required string Payload { get; set; }
}

internal sealed class PlanModelConfiguration : IEntityTypeConfiguration<PlanModel>
{
    public void Configure(EntityTypeBuilder<PlanModel> builder)
    {
        builder.ToTable("plans");
        builder.HasKey(plan => plan.Id);
        builder.Property(plan => plan.Id).HasColumnName("id").HasColumnType("TEXT").IsRequired();
        builder.Property(plan => plan.Version).HasColumnName("version").HasColumnType("INTEGER")
            .IsRequired().IsConcurrencyToken();
        builder.Property(plan => plan.Payload).HasColumnName("payload").HasColumnType("TEXT")
            .IsRequired().IsConcurrencyToken();
    }
}
