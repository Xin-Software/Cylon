using Cylon.Infrastructure.Persistence.Models;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqlitePersistenceContext(DbContextOptions<SqlitePersistenceContext> options)
    : DbContext(options)
{
    public DbSet<WorkItemModel> WorkItems => Set<WorkItemModel>();
    public DbSet<WorkItemDependencyModel> WorkItemDependencies => Set<WorkItemDependencyModel>();
    public DbSet<AgentProfileModel> AgentProfiles => Set<AgentProfileModel>();
    public DbSet<WorkActorModel> WorkActors => Set<WorkActorModel>();
    public DbSet<WorkExecutionModel> WorkExecutions => Set<WorkExecutionModel>();
    public DbSet<WorkReviewModel> WorkReviews => Set<WorkReviewModel>();
    public DbSet<WorkItemRetrospectiveModel> WorkItemRetrospectives => Set<WorkItemRetrospectiveModel>();
    public DbSet<AuditEntryModel> AuditEntries => Set<AuditEntryModel>();
    public DbSet<PlanModel> Plans => Set<PlanModel>();
    public DbSet<KnowledgeDocumentModel> KnowledgeDocuments => Set<KnowledgeDocumentModel>();
    public DbSet<KnowledgeRevisionModel> KnowledgeRevisions => Set<KnowledgeRevisionModel>();
    public DbSet<KnowledgeTypeModel> KnowledgeTypes => Set<KnowledgeTypeModel>();
    public DbSet<KnowledgeTagModel> KnowledgeTags => Set<KnowledgeTagModel>();
    public DbSet<KnowledgeDocumentTagModel> KnowledgeDocumentTags => Set<KnowledgeDocumentTagModel>();
    public DbSet<KnowledgeSourceModel> KnowledgeSources => Set<KnowledgeSourceModel>();
    public DbSet<KnowledgeDocumentSourceModel> KnowledgeDocumentSources => Set<KnowledgeDocumentSourceModel>();
    public DbSet<KnowledgeRevisionTagModel> KnowledgeRevisionTags => Set<KnowledgeRevisionTagModel>();
    public DbSet<KnowledgeRevisionSourceModel> KnowledgeRevisionSources => Set<KnowledgeRevisionSourceModel>();
    public DbSet<KnowledgeAliasModel> KnowledgeAliases => Set<KnowledgeAliasModel>();
    public DbSet<KnowledgeSourceDocumentModel> KnowledgeSourceDocuments => Set<KnowledgeSourceDocumentModel>();
    public DbSet<KnowledgeEdgeModel> KnowledgeEdges => Set<KnowledgeEdgeModel>();
    public DbSet<KnowledgeEdgeHistoryModel> KnowledgeEdgeHistory => Set<KnowledgeEdgeHistoryModel>();
    public DbSet<KnowledgeChangeModel> KnowledgeChanges => Set<KnowledgeChangeModel>();
    public DbSet<KnowledgeIndexingJobModel> KnowledgeIndexingJobs => Set<KnowledgeIndexingJobModel>();
    public DbSet<KnowledgeEmbeddingModel> KnowledgeEmbeddings => Set<KnowledgeEmbeddingModel>();
    public DbSet<KnowledgeCorpusMetaModel> KnowledgeCorpusMetadata => Set<KnowledgeCorpusMetaModel>();
    public DbSet<KnowledgeReviewModel> KnowledgeReviews => Set<KnowledgeReviewModel>();
    public DbSet<KnowledgeFtsModel> KnowledgeFts => Set<KnowledgeFtsModel>();

    public IQueryable<KnowledgeFtsModel> SearchKnowledgeFts(string query, string rank) =>
        FromExpression(() => SearchKnowledgeFts(query, rank));

    public override int SaveChanges()
    {
        try
        {
            return base.SaveChanges();
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException sqliteException)
        {
            ExceptionDispatchInfo.Capture(sqliteException).Throw();
            throw;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SqlitePersistenceContext).Assembly);
        modelBuilder.HasDbFunction(typeof(SqlitePersistenceContext).GetMethod(nameof(SearchKnowledgeFts))!)
            .HasName("knowledge_documents_fts");
        modelBuilder.HasDbFunction(typeof(SqliteDatabaseFunctions).GetMethod(nameof(SqliteDatabaseFunctions.JsonExtractInteger))!)
            .HasName("json_extract").IsBuiltIn();
        modelBuilder.HasDbFunction(typeof(SqliteDatabaseFunctions).GetMethod(nameof(SqliteDatabaseFunctions.JsonExtractText))!)
            .HasName("json_extract").IsBuiltIn();
        modelBuilder.HasDbFunction(typeof(SqliteDatabaseFunctions).GetMethod(
                nameof(SqliteDatabaseFunctions.JulianDay), [typeof(string)])!)
            .HasName("julianday").IsBuiltIn();
        modelBuilder.HasDbFunction(typeof(SqliteDatabaseFunctions).GetMethod(
                nameof(SqliteDatabaseFunctions.JulianDay), [typeof(string), typeof(string)])!)
            .HasName("julianday").IsBuiltIn();
        modelBuilder.HasDbFunction(typeof(SqliteDatabaseFunctions).GetMethod(nameof(SqliteDatabaseFunctions.Length))!)
            .HasName("length").IsBuiltIn();
        modelBuilder.HasDbFunction(typeof(SqliteDatabaseFunctions).GetMethod(nameof(SqliteDatabaseFunctions.Lower))!)
            .HasName("lower").IsBuiltIn();
    }
}

internal static class SqliteDatabaseFunctions
{
    public static int JsonExtractInteger(string payload, string path) => throw new NotSupportedException();
    public static string? JsonExtractText(string payload, string path) => throw new NotSupportedException();
    public static double JulianDay(string value) => throw new NotSupportedException();
    public static double JulianDay(string value, string modifier) => throw new NotSupportedException();
    public static int Length(string value) => throw new NotSupportedException();
    public static string Lower(string value) => throw new NotSupportedException();
}
