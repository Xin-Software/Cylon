using Cylon.Application.Auditing;
using Cylon.Application.WorkItems;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.WorkItems;

public sealed class WorkItemConcurrencyTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000001")),
        new DateTimeOffset(2026, 11, 9, 1, 0, 0, TimeSpan.Zero));

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData("ready")]
    [InlineData("cancel")]
    [InlineData("dependencies")]
    [InlineData("criteria")]
    [InlineData("decompose")]
    public async Task SendAsync_StaleExpectedVersion_PreservesItemAuditAndChildren(string operation)
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (itemId, dependencyId) = await Seed(services);
        var store = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var bus = services.GetRequiredService<ICommandBus>();
        var initial = (await store.LoadAsync(itemId)).Value!;
        var expectedVersion = initial.Version;

        var changed = operation == "criteria"
            ? await Send(bus, "dependencies", itemId, dependencyId, Context, null)
            : await Send(bus, "criteria", itemId, dependencyId, Context, null);
        Assert.Null(changed);

        var beforeState = WorkItemState();
        var beforeItems = Sql("SELECT COUNT(*) FROM work_items");
        var beforeDependencies = Sql("SELECT COUNT(*) FROM work_item_dependencies");
        var auditLog = services.GetRequiredService<IAuditLog>();
        var beforeAudit = await auditLog.ReadAllAsync();

        var error = await Send(bus, operation, itemId, dependencyId, Context, expectedVersion);

        Assert.IsType<ConcurrencyError>(error);
        Assert.Equal(beforeState, WorkItemState());
        Assert.Equal(beforeItems, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(beforeDependencies, Sql("SELECT COUNT(*) FROM work_item_dependencies"));
        Assert.Equal(beforeAudit, await auditLog.ReadAllAsync());
    }

    [Theory]
    [InlineData("ready", true)]
    [InlineData("ready", false)]
    [InlineData("cancel", true)]
    [InlineData("cancel", false)]
    [InlineData("dependencies", true)]
    [InlineData("dependencies", false)]
    [InlineData("criteria", true)]
    [InlineData("criteria", false)]
    [InlineData("decompose", true)]
    [InlineData("decompose", false)]
    public async Task SendAsync_CurrentOrOmittedExpectedVersion_CommitsMutation(
        string operation, bool includeExpectedVersion)
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (itemId, dependencyId) = await Seed(services);
        var initial = (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(itemId)).Value!;

        var error = await Send(
            services.GetRequiredService<ICommandBus>(),
            operation,
            itemId,
            dependencyId,
            Context,
            includeExpectedVersion ? initial.Version : null);

        Assert.Null(error);
        var updated = (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(itemId)).Value!;
        Assert.Equal(initial.Version + 1, updated.Version);
        if (operation == "ready")
            Assert.Equal(WorkItemStatus.Ready, updated.Status);
        if (operation == "cancel")
            Assert.Equal(WorkItemStatus.Cancelled, updated.Status);
        if (operation == "dependencies")
            Assert.Equal([dependencyId], updated.Dependencies);
        if (operation == "criteria")
            Assert.Single(updated.VerificationCriteria);
        if (operation == "decompose")
            Assert.Equal(3L, Sql("SELECT COUNT(*) FROM work_items"));
    }

    [Theory]
    [InlineData("ready", 0)]
    [InlineData("ready", -1)]
    [InlineData("cancel", 0)]
    [InlineData("cancel", -1)]
    [InlineData("dependencies", 0)]
    [InlineData("dependencies", -1)]
    [InlineData("criteria", 0)]
    [InlineData("criteria", -1)]
    [InlineData("decompose", 0)]
    [InlineData("decompose", -1)]
    public async Task SendAsync_InvalidExpectedVersion_ReturnsValidationError(
        string operation, int expectedVersion)
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (itemId, dependencyId) = await Seed(services);
        var payload = ItemPayload(itemId);
        var auditLog = services.GetRequiredService<IAuditLog>();
        var audit = await auditLog.ReadAllAsync();

        var error = await Send(
            services.GetRequiredService<ICommandBus>(),
            operation,
            itemId,
            dependencyId,
            Context,
            expectedVersion);

        Assert.IsType<ValidationError>(error);
        Assert.Equal(payload, ItemPayload(itemId));
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(audit, await auditLog.ReadAllAsync());
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("dependencies")]
    [InlineData("criteria")]
    public async Task SendAsync_NoOpMutation_DoesNotBumpVersionOrAppendAudit(string operation)
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (itemId, dependencyId) = await Seed(services);
        var store = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var before = (await store.LoadAsync(itemId)).Value!;
        if (operation == "ready")
        {
            Assert.Null(await Send(
                services.GetRequiredService<ICommandBus>(),
                operation,
                itemId,
                dependencyId,
                Context,
                before.Version));
            before = (await store.LoadAsync(itemId)).Value!;
        }
        var payload = ItemPayload(itemId);
        var auditLog = services.GetRequiredService<IAuditLog>();
        var audit = await auditLog.ReadAllAsync();

        var error = await Send(
            services.GetRequiredService<ICommandBus>(),
            operation,
            itemId,
            dependencyId,
            Context,
            before.Version,
            noOp: true);

        Assert.Null(error);
        Assert.Equal(before.Version, (await store.LoadAsync(itemId)).Value!.Version);
        Assert.Equal(payload, ItemPayload(itemId));
        Assert.Equal(audit, await auditLog.ReadAllAsync());
    }

    private async Task<(WorkItemId Item, WorkItemId Dependency)> Seed(IServiceProvider services)
    {
        var bus = services.GetRequiredService<ICommandBus>();
        var item = await bus.SendAsync<CreateWorkItemCommand, WorkItemId>(
            new("Parent", "Parent description", WorkItemKind.General, Context));
        var dependency = await bus.SendAsync<CreateWorkItemCommand, WorkItemId>(
            new("Dependency", "Dependency description", WorkItemKind.General, Context));
        Assert.True(item.IsSuccess, item.Error?.ToString());
        Assert.True(dependency.IsSuccess, dependency.Error?.ToString());
        return (item.Value, dependency.Value);
    }

    private static async Task<Error?> Send(
        ICommandBus bus,
        string operation,
        WorkItemId itemId,
        WorkItemId dependencyId,
        MutationContext context,
        int? expectedVersion,
        bool noOp = false)
    {
        switch (operation)
        {
            case "ready":
                return (await bus.SendAsync<MarkWorkItemReadyCommand, WorkItemId>(
                    new(itemId, context, expectedVersion))).Error;
            case "cancel":
                return (await bus.SendAsync<CancelWorkItemCommand, WorkItemId>(
                    new(itemId, "No longer needed", context, expectedVersion))).Error;
            case "dependencies":
                return (await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemId>(
                    new(itemId, noOp ? [] : [dependencyId], context, expectedVersion))).Error;
            case "criteria":
                VerificationCriterion[] criteria = noOp ? [] : [NewCriterion()];
                return (await bus.SendAsync<SetWorkItemVerificationCriteriaCommand, WorkItemId>(
                    new(itemId, criteria, context, expectedVersion))).Error;
            case "decompose":
                WorkItemChildSpecification[] children =
                [
                    new(new WorkItemId(Guid.NewGuid()), itemId, "Child", "Child description",
                        WorkItemKind.General, [], [])
                ];
                return (await bus.SendAsync<DecomposeWorkItemCommand, WorkItemId[]>(
                    new(itemId, children, context, expectedVersion))).Error;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }

    private string ItemPayload(WorkItemId id)
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload FROM work_items WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.Value.ToString());
        return (string)command.ExecuteScalar()!;
    }

    private (string Id, string Payload)[] WorkItemState()
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, payload FROM work_items ORDER BY id";
        using var reader = command.ExecuteReader();
        var rows = new List<(string Id, string Payload)>();
        while (reader.Read())
            rows.Add((reader.GetString(0), reader.GetString(1)));
        return rows.ToArray();
    }

    private long Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddApplicationFrameworkServices();
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(UnitOfWorkMiddleware<,>));
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(DispatchEventsMiddleware<,>));
        services.AddCommandHandlersFromAssembly(typeof(CreateWorkItemHandler).Assembly);
        services.AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        services.AddSqlitePersistence(_database.Path);
        return services.BuildServiceProvider();
    }

    private static VerificationCriterion NewCriterion() => new()
    {
        Id = new VerificationCriterionId(Guid.NewGuid()),
        Description = "Check result",
        VerificationMethod = VerificationMethod.Manual
    };
}
