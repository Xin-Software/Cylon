using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeAliasModel
{
    public required string OldReference { get; init; }
    public required string DocumentId { get; init; }
    public required string CreatedAt { get; init; }
}

internal sealed class KnowledgeAliasModelConfiguration : IEntityTypeConfiguration<KnowledgeAliasModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeAliasModel> builder)
    {
        builder.ToTable("knowledge_aliases");
        builder.HasKey(alias => alias.OldReference);
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(alias => alias.DocumentId)
            .OnDelete(DeleteBehavior.NoAction);
        builder.Property(alias => alias.OldReference).HasColumnName("old_reference").HasColumnType("TEXT");
        builder.Property(alias => alias.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(alias => alias.CreatedAt).HasColumnName("created_at").HasColumnType("TEXT");
    }
}
