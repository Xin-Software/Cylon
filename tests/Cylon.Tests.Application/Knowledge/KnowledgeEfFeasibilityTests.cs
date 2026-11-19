using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Text;

namespace Cylon.Tests.Application.Knowledge;

public sealed class KnowledgeEfFeasibilityTests
{
    [Fact]
    public async Task Fts5TableValuedFunction_PreservesMatchBm25AndBinaryTies()
    {
        using var database = new SqliteTestDatabase();
        SqliteDatabaseInitializer.Initialize(database.Path);
        SeedFtsRows(database.Path);

        var options = new DbContextOptionsBuilder<FtsProbeContext>()
            .UseSqlite($"Data Source={database.Path};Pooling=False")
            .Options;
        await using var context = new FtsProbeContext(options);
        var expected = ReadBaseline(database.Path, "cobalt");

        var rankedQuery = context.SearchDocuments("cobalt", "bm25()")
            .OrderBy(row => row.Rank)
            .ThenBy(row => EF.Functions.Collate(row.Reference, "BINARY"))
            .Select(row => new RankedReference(row.Reference, row.Rank));
        var sql = rankedQuery.ToQueryString();
        Assert.Contains("\"knowledge_documents_fts\"(", sql);
        Assert.Contains("\"rank\"", sql);
        Assert.Contains("COLLATE BINARY", sql);

        var actual = await rankedQuery.ToArrayAsync();

        Assert.Equal(expected, actual);
        Assert.Equal(
            ["concept:a", "concept:b", "concept:c"],
            actual.Select(row => row.Reference));
        Assert.Equal(actual[1].Rank, actual[2].Rank);
    }

    [Fact]
    public async Task Fts5EntityWrite_RollsBackTheIndexUpdate()
    {
        using var database = new SqliteTestDatabase();
        SqliteDatabaseInitializer.Initialize(database.Path);

        var commands = new StringBuilder();
        var options = new DbContextOptionsBuilder<FtsProbeContext>()
            .UseSqlite($"Data Source={database.Path};Pooling=False")
            .LogTo(message => commands.AppendLine(message), LogLevel.Information)
            .Options;
        await using var context = new FtsProbeContext(options);
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            context.Documents.Add(new FtsProbeRow
            {
                RowId = 42,
                DocumentId = "write-probe",
                Reference = "concept:write-probe",
                Title = "write probe",
                Description = "",
                Tags = "",
                Content = "zirconium transaction probe",
                Metadata = "{}"
            });
            await context.SaveChangesAsync();
            Assert.Equal(1, await context.Documents.CountAsync(row => row.DocumentId == "write-probe"));
            Assert.Equal(
                1,
                await context.SearchDocuments("zirconium", "bm25()").CountAsync(row => row.DocumentId == "write-probe"));
            await transaction.RollbackAsync();
        }

        Assert.Contains("INSERT INTO \"knowledge_documents_fts\"", commands.ToString());
        Assert.Contains("\"rowid\"", commands.ToString());
        Assert.DoesNotContain("RETURNING", commands.ToString());
        var count = await context.Documents
            .CountAsync(row => row.DocumentId == "write-probe");
        Assert.Equal(0, count);
        Assert.Empty(await context.SearchDocuments("zirconium", "bm25()").ToArrayAsync());
    }

    private static void SeedFtsRows(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO knowledge_documents_fts
                (document_id, reference, title, description, tags, content, metadata)
            VALUES
                ('a', 'concept:a', 'a', '', '', 'cobalt cobalt cobalt details', '{}'),
                ('b', 'concept:b', 'b', '', '', 'cobalt detail', '{}'),
                ('c', 'concept:c', 'c', '', '', 'cobalt detail', '{}');
            INSERT INTO knowledge_documents_fts(knowledge_documents_fts, rank)
                VALUES ('rank', 'bm25(0,0,0,0,0,0,0)')
            """;
        command.ExecuteNonQuery();
    }

    private static RankedReference[] ReadBaseline(string path, string query)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT reference, bm25(knowledge_documents_fts)
            FROM knowledge_documents_fts
            WHERE knowledge_documents_fts MATCH $query
            ORDER BY bm25(knowledge_documents_fts), reference COLLATE BINARY
            """;
        command.Parameters.AddWithValue("$query", query);
        using var reader = command.ExecuteReader();
        var results = new List<RankedReference>();
        while (reader.Read())
            results.Add(new RankedReference(reader.GetString(0), reader.GetDouble(1)));
        return results.ToArray();
    }

    private sealed class FtsProbeContext(DbContextOptions<FtsProbeContext> options) : DbContext(options)
    {
        public DbSet<FtsProbeRow> Documents => Set<FtsProbeRow>();

        public IQueryable<FtsProbeRow> SearchDocuments(string query, string rank) =>
            FromExpression(() => SearchDocuments(query, rank));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            var fts = modelBuilder.Entity<FtsProbeRow>();
            fts.ToTable("knowledge_documents_fts");
            fts.HasKey(row => row.RowId);
            fts.Property(row => row.RowId).HasColumnName("rowid").ValueGeneratedNever();
            fts.Property(row => row.DocumentId).HasColumnName("document_id");
            fts.Property(row => row.Reference).HasColumnName("reference");
            fts.Property(row => row.Title).HasColumnName("title");
            fts.Property(row => row.Description).HasColumnName("description");
            fts.Property(row => row.Tags).HasColumnName("tags");
            fts.Property(row => row.Content).HasColumnName("content");
            fts.Property(row => row.Metadata).HasColumnName("metadata");
            fts.Property(row => row.Rank).HasColumnName("rank");

            modelBuilder.HasDbFunction(
                    typeof(FtsProbeContext).GetMethod(nameof(SearchDocuments))!)
                .HasName("knowledge_documents_fts");
        }
    }

    private sealed class FtsProbeRow
    {
        public long RowId { get; set; }
        public string DocumentId { get; set; } = "";
        public string Reference { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Tags { get; set; } = "";
        public string Content { get; set; } = "";
        public string Metadata { get; set; } = "";
        public double Rank { get; set; }
    }

    private sealed record RankedReference(string Reference, double Rank);
}
