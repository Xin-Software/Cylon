using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class AgentProfileModel
{
    public required string Id { get; init; }
    public int Version { get; set; }
    public required string Payload { get; set; }
}

internal sealed class AgentProfileModelConfiguration : IEntityTypeConfiguration<AgentProfileModel>
{
    public void Configure(EntityTypeBuilder<AgentProfileModel> builder)
    {
        builder.ToTable("agent_profiles");
        builder.HasKey(profile => profile.Id);
        builder.Property(profile => profile.Id).HasColumnName("id").HasColumnType("TEXT").IsRequired();
        builder.Property(profile => profile.Version).HasColumnName("version").HasColumnType("INTEGER")
            .IsRequired().IsConcurrencyToken();
        builder.Property(profile => profile.Payload).HasColumnName("payload").HasColumnType("TEXT")
            .IsRequired().IsConcurrencyToken();
    }
}
