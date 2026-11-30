using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cylon.Infrastructure.Persistence.Models;

internal sealed class KnowledgeCorpusMetaModel
{
    public required string Key { get; init; }
    public required string Value { get; set; }
}

internal sealed class KnowledgeCorpusMetaModelConfiguration : IEntityTypeConfiguration<KnowledgeCorpusMetaModel>
{
    public void Configure(EntityTypeBuilder<KnowledgeCorpusMetaModel> builder)
    {
        builder.ToTable("knowledge_corpus_meta");
        builder.HasKey(metadata => metadata.Key);
        builder.Property(metadata => metadata.Key).HasColumnName("key").HasColumnType("TEXT");
        builder.Property(metadata => metadata.Value).HasColumnName("value").HasColumnType("TEXT");
    }
}
