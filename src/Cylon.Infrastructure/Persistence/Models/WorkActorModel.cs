using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class WorkActorModel
{
    public required string Id { get; init; }
    public int Version { get; set; }
    public string? ProfileId { get; set; }
    public required string Payload { get; set; }
}

internal sealed class WorkActorModelConfiguration : IEntityTypeConfiguration<WorkActorModel>
{
    public void Configure(EntityTypeBuilder<WorkActorModel> builder)
    {
        builder.ToTable("work_actors");
        builder.HasKey(actor => actor.Id);
        builder.Property(actor => actor.Id).HasColumnName("id").HasColumnType("TEXT").IsRequired();
        builder.Property(actor => actor.Version).HasColumnName("version").HasColumnType("INTEGER")
            .IsRequired().IsConcurrencyToken();
        builder.Property(actor => actor.ProfileId).HasColumnName("profile_id").HasColumnType("TEXT");
        builder.Property(actor => actor.Payload).HasColumnName("payload").HasColumnType("TEXT")
            .IsRequired().IsConcurrencyToken();
        builder.HasOne<AgentProfileModel>().WithMany().HasForeignKey(actor => actor.ProfileId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
