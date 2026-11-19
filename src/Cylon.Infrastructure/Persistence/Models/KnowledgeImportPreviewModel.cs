using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeImportPreviewModel
{
    public required string SubmissionId { get; init; }
    public required string Fingerprint { get; init; }
    public required string Preview { get; init; }
    public required string Baseline { get; init; }
    public required string ExpiresAt { get; init; }
    public string? Payload { get; init; }
    public long PayloadBytes { get; init; }
}

internal sealed class KnowledgeImportPreviewModelConfiguration : IEntityTypeConfiguration<KnowledgeImportPreviewModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeImportPreviewModel> builder)
    {
        builder.ToTable("knowledge_import_previews", table =>
            table.HasCheckConstraint("CK_knowledge_import_previews_payload_bytes", "payload_bytes >= 0"));
        builder.HasKey(preview => preview.SubmissionId);
        builder.Property(preview => preview.SubmissionId).HasColumnName("submission_id").HasColumnType("TEXT");
        builder.Property(preview => preview.Fingerprint).HasColumnName("fingerprint").HasColumnType("TEXT");
        builder.Property(preview => preview.Preview).HasColumnName("preview").HasColumnType("TEXT");
        builder.Property(preview => preview.Baseline).HasColumnName("baseline").HasColumnType("TEXT");
        builder.Property(preview => preview.ExpiresAt).HasColumnName("expires_at").HasColumnType("TEXT");
        builder.Property(preview => preview.Payload).HasColumnName("payload").HasColumnType("TEXT");
        builder.Property(preview => preview.PayloadBytes).HasColumnName("payload_bytes").HasColumnType("INTEGER");
    }
}
