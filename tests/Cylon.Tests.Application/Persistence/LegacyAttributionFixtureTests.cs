using Cylon.Application.Auditing;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Plans;
using Cylon.Application.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Application.WorkReviews;
using Cylon.Domain;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using ContractAttributionKind = Cylon.Application.Contracts.AttributionKind;
using ContractAttributionSource = Cylon.Application.Contracts.AttributionSource;
using ContractCallerAttribution = Cylon.Application.Contracts.CallerAttribution;

namespace Cylon.Tests.Application.Persistence;

public sealed class LegacyAttributionFixtureTests : IDisposable
{
    private static readonly Guid PlanId = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid ActiveItemId = Guid.Parse("20000000-0000-4000-8000-000000000001");
    private static readonly Guid PendingReviewItemId = Guid.Parse("20000000-0000-4000-8000-000000000002");
    private static readonly Guid HistoricalReviewItemId = Guid.Parse("20000000-0000-4000-8000-000000000003");
    private static readonly Guid ActiveExecutionId = Guid.Parse("30000000-0000-4000-8000-000000000001");
    private static readonly Guid PendingExecutionId = Guid.Parse("30000000-0000-4000-8000-000000000002");
    private static readonly Guid HistoricalActorId = Guid.Parse("12000000-0000-4000-8000-000000000003");
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task LegacyFixture_ReadsAgreementsAttemptsReviewsAndUnresolvedActorIds()
    {
        using (var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            Assert.Equal(0, Convert.ToInt32(command.ExecuteScalar()));
            command.CommandText = File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql"));
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version";
            Assert.Equal(6, Convert.ToInt32(command.ExecuteScalar()));
        }

        var historicalRows = ReadHistoricalRows();
        SqliteDatabaseInitializer.Initialize(_database.Path);
        Assert.Equal(historicalRows, ReadHistoricalRows());
        SqliteDatabaseInitializer.Initialize(_database.Path);
        Assert.Equal(historicalRows, ReadHistoricalRows());

        using var provider = new ServiceCollection()
            .AddSqlitePersistence(_database.Path)
            .BuildServiceProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        var plans = await services.GetRequiredService<IPlanReadStore>()
            .ReadPageAsync(0, 10, PlanStatus.Agreed);
        var plan = Assert.Single(plans.Value!.Items);
        Assert.Equal(PlanId, plan.Id);
        Assert.Equal(7, plan.Version);
        Assert.Equal(4, plan.Revision);
        Assert.Equal(plan.Revision, plan.AgreedRevision);
        Assert.Equal(Guid.Parse("11000000-0000-4000-8000-000000000001"), plan.AgreedBy);
        Assert.Equal(DateTimeOffset.Parse("2026-11-07T10:00:00+00:00"), plan.AgreedAt);
        Assert.Equal(DateTimeOffset.Parse("2026-11-07T09:00:00+00:00"), plan.CreatedAt);
        Assert.Equal(DateTimeOffset.Parse("2026-11-07T10:00:00+00:00"), plan.UpdatedAt);
        Assert.Equal(new ContractCallerAttribution(
                ContractAttributionKind.Unknown, null, ContractAttributionSource.Legacy),
            plan.AgreementAttribution);

        var workItems = await services.GetRequiredService<IWorkItemReadStore>()
            .ReadPageAsync(0, 10, null, null, null);
        var activeItem = Assert.Single(workItems.Value!.Items, item => item.Id == ActiveItemId);
        Assert.Equal(WorkItemStatus.InProgress, activeItem.Status);
        Assert.Equal(ActiveExecutionId, activeItem.CurrentExecutionId);
        Assert.Equal(3, activeItem.AttemptCount);

        var pendingItem = Assert.Single(workItems.Value.Items, item => item.Id == PendingReviewItemId);
        Assert.Equal(WorkItemStatus.AwaitingReview, pendingItem.Status);
        Assert.Equal("The review criterion remains available.", pendingItem.VerificationCriteria.Single().Description);
        Assert.Equal(PendingExecutionId, pendingItem.CurrentExecutionId);

        var activeExecutions = await services.GetRequiredService<IWorkExecutionReadStore>()
            .ReadForWorkItemAsync(ActiveItemId);
        var activeExecution = Assert.Single(activeExecutions.Value!);
        Assert.Equal("legacy-provider", activeExecution.Provider);
        Assert.Equal("legacy-model", activeExecution.Model);
        Assert.Equal(Guid.Parse("12000000-0000-4000-8000-000000000001"), activeExecution.ExecutorId);
        Assert.Equal(new Cylon.Application.Contracts.CallerAttribution(
            Cylon.Application.Contracts.AttributionKind.Agent, null,
            Cylon.Application.Contracts.AttributionSource.Legacy), activeExecution.StartAttribution);
        Assert.Null(activeExecution.CompletionAttribution);
        Assert.Null(activeExecution.CompletedAt);

        var pendingExecutions = await services.GetRequiredService<IWorkExecutionReadStore>()
            .ReadForWorkItemAsync(PendingReviewItemId);
        var pendingExecution = Assert.Single(pendingExecutions.Value!);
        Assert.Equal(WorkExecutionOutcome.Succeeded, pendingExecution.Outcome);
        Assert.Equal("legacy-review-model", pendingExecution.Model);
        Assert.Equal(new Cylon.Application.Contracts.CallerAttribution(
            Cylon.Application.Contracts.AttributionKind.Unknown, null,
            Cylon.Application.Contracts.AttributionSource.Legacy), pendingExecution.CompletionAttribution);
        Assert.Empty((await services.GetRequiredService<IWorkReviewReadStore>()
            .ReadForWorkItemAsync(PendingReviewItemId)).Value!);

        var historicalReviews = await services.GetRequiredService<IWorkReviewReadStore>()
            .ReadForWorkItemAsync(HistoricalReviewItemId);
        var historicalReview = Assert.Single(historicalReviews.Value!);
        Assert.True(historicalReview.IsSelfReview);
        Assert.Equal(HistoricalActorId, historicalReview.ExecutorId);
        Assert.Equal(HistoricalActorId, historicalReview.ReviewerId);
        Assert.True(historicalReview.CriterionResults.Single().Passed);
        Assert.Equal(new Cylon.Application.Contracts.CallerAttribution(
            Cylon.Application.Contracts.AttributionKind.Unknown, null,
            Cylon.Application.Contracts.AttributionSource.Legacy), historicalReview.ReviewAttribution);

        var auditEntries = await services.GetRequiredService<IAuditLog>().ReadAllAsync();
        Assert.Equal(3, auditEntries.Count);
        Assert.All(auditEntries, entry =>
        {
            Assert.NotNull(entry.ActorId);
            Assert.Equal(Cylon.Domain.CallerAttribution.UnknownLegacy(), entry.Attribution);
        });
        Assert.Contains(auditEntries, entry => entry.AggregateId == PlanId
            && entry.SchemaVersion == 1
            && entry.SerializedPayload.Contains("\"AgreedRevision\":4", StringComparison.Ordinal));
        Assert.Contains(auditEntries, entry => entry.AggregateId == ActiveExecutionId
            && entry.SerializedPayload.Contains("\"Provider\":\"legacy-provider\"", StringComparison.Ordinal)
            && entry.SerializedPayload.Contains("\"Model\":\"legacy-model\"", StringComparison.Ordinal));
        Assert.Contains(auditEntries, entry => entry.AggregateId == historicalReview.Id
            && entry.SerializedPayload.Contains("\"IsSelfReview\":true", StringComparison.Ordinal));

        using var verifyConnection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        verifyConnection.Open();
        using var verifyCommand = verifyConnection.CreateCommand();
        verifyCommand.CommandText = "SELECT COUNT(*) FROM work_actors";
        Assert.Equal(0L, verifyCommand.ExecuteScalar());
    }

    private string[] ReadHistoricalRows()
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        var rows = new List<string>();
        foreach (var table in new[] { "plans", "work_items", "work_executions", "work_reviews", "audit_entries" })
        {
            using var command = connection.CreateCommand();
            var columns = table == "audit_entries"
                ? "sequence, entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id, occurred_at, event_type, schema_version, payload"
                : "*";
            command.CommandText = $"SELECT {columns} FROM {table} ORDER BY rowid";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(table + System.Text.Json.JsonSerializer.Serialize(values));
            }
        }
        return rows.ToArray();
    }
}
