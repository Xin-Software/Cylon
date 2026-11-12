using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class AuditEntryModel
{
    public long Sequence { get; set; }
    public required string EntryId { get; init; }
    public required string AggregateType { get; init; }
    public required string AggregateId { get; init; }
    public int AggregateVersion { get; init; }
    public string? ActorId { get; init; }
    public string? Attribution { get; init; }
    public required string OccurredAt { get; init; }
    public required string EventType { get; init; }
    public int SchemaVersion { get; init; }
    public required string Payload { get; init; }
}

internal sealed class AuditEntryModelConfiguration : IEntityTypeConfiguration<AuditEntryModel>
{
    public void Configure(EntityTypeBuilder<AuditEntryModel> builder)
    {
        builder.ToTable("audit_entries");
        builder.HasKey(entry => entry.Sequence);
        builder.Property(entry => entry.Sequence).HasColumnName("sequence").HasColumnType("INTEGER")
            .ValueGeneratedOnAdd().HasAnnotation("Sqlite:Autoincrement", true);
        builder.Property(entry => entry.EntryId).HasColumnName("entry_id").HasColumnType("TEXT").IsRequired();
        builder.Property(entry => entry.AggregateType).HasColumnName("aggregate_type").HasColumnType("TEXT").IsRequired();
        builder.Property(entry => entry.AggregateId).HasColumnName("aggregate_id").HasColumnType("TEXT").IsRequired();
        builder.Property(entry => entry.AggregateVersion).HasColumnName("aggregate_version")
            .HasColumnType("INTEGER").IsRequired();
        builder.Property(entry => entry.ActorId).HasColumnName("actor_id").HasColumnType("TEXT");
        builder.Property(entry => entry.Attribution).HasColumnName("attribution").HasColumnType("TEXT");
        builder.Property(entry => entry.OccurredAt).HasColumnName("occurred_at").HasColumnType("TEXT").IsRequired();
        builder.Property(entry => entry.EventType).HasColumnName("event_type").HasColumnType("TEXT").IsRequired();
        builder.Property(entry => entry.SchemaVersion).HasColumnName("schema_version").HasColumnType("INTEGER").IsRequired();
        builder.Property(entry => entry.Payload).HasColumnName("payload").HasColumnType("TEXT").IsRequired();
        builder.HasIndex(entry => entry.EntryId).IsUnique();
        builder.HasIndex(entry => new { entry.AggregateType, entry.AggregateId, entry.Sequence })
            .HasDatabaseName("audit_entries_aggregate_sequence");
    }
}
