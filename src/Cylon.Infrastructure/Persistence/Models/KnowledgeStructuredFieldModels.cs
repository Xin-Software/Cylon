using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeTypeModel
{
    public required string DocumentId { get; init; }
    public required string Type { get; init; }
}

internal sealed class KnowledgeTypeModelConfiguration : IEntityTypeConfiguration<KnowledgeTypeModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeTypeModel> builder)
    {
        builder.ToTable("knowledge_types");
        builder.HasKey(item => item.DocumentId);
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(item => item.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(item => item.Type).HasColumnName("type").HasColumnType("TEXT");
    }
}

internal sealed class KnowledgeTagModel
{
    public required string Tag { get; init; }
}

internal sealed class KnowledgeTagModelConfiguration : IEntityTypeConfiguration<KnowledgeTagModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeTagModel> builder)
    {
        builder.ToTable("knowledge_tags");
        builder.HasKey(item => item.Tag);
        builder.Property(item => item.Tag).HasColumnName("tag").HasColumnType("TEXT");
    }
}

internal sealed class KnowledgeDocumentTagModel
{
    public required string DocumentId { get; init; }
    public required string Tag { get; init; }
    public int Position { get; init; }
}

internal sealed class KnowledgeDocumentTagModelConfiguration : IEntityTypeConfiguration<KnowledgeDocumentTagModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeDocumentTagModel> builder)
    {
        builder.ToTable("knowledge_document_tags");
        builder.HasKey(item => new { item.DocumentId, item.Tag });
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(item => item.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<KnowledgeTagModel>().WithMany().HasForeignKey(item => item.Tag)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(item => item.Tag).HasColumnName("tag").HasColumnType("TEXT");
        builder.Property(item => item.Position).HasColumnName("position").HasColumnType("INTEGER");
    }
}

internal sealed class KnowledgeSourceModel
{
    public required string Resource { get; init; }
}

internal sealed class KnowledgeSourceModelConfiguration : IEntityTypeConfiguration<KnowledgeSourceModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeSourceModel> builder)
    {
        builder.ToTable("knowledge_sources");
        builder.HasKey(item => item.Resource);
        builder.Property(item => item.Resource).HasColumnName("resource").HasColumnType("TEXT");
    }
}

internal sealed class KnowledgeDocumentSourceModel
{
    public required string DocumentId { get; init; }
    public required string Resource { get; init; }
    public string? CitationId { get; init; }
    public string? Title { get; init; }
    public int Position { get; init; }
}

internal sealed class KnowledgeDocumentSourceModelConfiguration : IEntityTypeConfiguration<KnowledgeDocumentSourceModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeDocumentSourceModel> builder)
    {
        builder.ToTable("knowledge_document_sources");
        builder.HasKey(item => new { item.DocumentId, item.Resource });
        builder.HasOne<KnowledgeDocumentModel>().WithMany().HasForeignKey(item => item.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<KnowledgeSourceModel>().WithMany().HasForeignKey(item => item.Resource)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(item => item.Resource).HasColumnName("resource").HasColumnType("TEXT");
        builder.Property(item => item.CitationId).HasColumnName("citation_id").HasColumnType("TEXT");
        builder.Property(item => item.Title).HasColumnName("title").HasColumnType("TEXT");
        builder.Property(item => item.Position).HasColumnName("position").HasColumnType("INTEGER");
    }
}

internal sealed class KnowledgeRevisionTagModel
{
    public required string DocumentId { get; init; }
    public int Revision { get; init; }
    public required string Tag { get; init; }
    public int Position { get; init; }
}

internal sealed class KnowledgeRevisionTagModelConfiguration : IEntityTypeConfiguration<KnowledgeRevisionTagModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeRevisionTagModel> builder)
    {
        builder.ToTable("knowledge_revision_tags");
        builder.HasKey(item => new { item.DocumentId, item.Revision, item.Tag });
        builder.HasOne<KnowledgeRevisionModel>().WithMany()
            .HasForeignKey(item => new { item.DocumentId, item.Revision }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<KnowledgeTagModel>().WithMany().HasForeignKey(item => item.Tag)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(item => item.Revision).HasColumnName("revision").HasColumnType("INTEGER");
        builder.Property(item => item.Tag).HasColumnName("tag").HasColumnType("TEXT");
        builder.Property(item => item.Position).HasColumnName("position").HasColumnType("INTEGER");
    }
}

internal sealed class KnowledgeRevisionSourceModel
{
    public required string DocumentId { get; init; }
    public int Revision { get; init; }
    public required string Resource { get; init; }
    public string? CitationId { get; init; }
    public string? Title { get; init; }
    public int Position { get; init; }
}

internal sealed class KnowledgeRevisionSourceModelConfiguration : IEntityTypeConfiguration<KnowledgeRevisionSourceModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeRevisionSourceModel> builder)
    {
        builder.ToTable("knowledge_revision_sources");
        builder.HasKey(item => new { item.DocumentId, item.Revision, item.Resource });
        builder.HasOne<KnowledgeRevisionModel>().WithMany()
            .HasForeignKey(item => new { item.DocumentId, item.Revision }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<KnowledgeSourceModel>().WithMany().HasForeignKey(item => item.Resource)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.DocumentId).HasColumnName("document_id").HasColumnType("TEXT");
        builder.Property(item => item.Revision).HasColumnName("revision").HasColumnType("INTEGER");
        builder.Property(item => item.Resource).HasColumnName("resource").HasColumnType("TEXT");
        builder.Property(item => item.CitationId).HasColumnName("citation_id").HasColumnType("TEXT");
        builder.Property(item => item.Title).HasColumnName("title").HasColumnType("TEXT");
        builder.Property(item => item.Position).HasColumnName("position").HasColumnType("INTEGER");
    }
}
