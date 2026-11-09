using Cylon.Application;
using Cylon.Application.WorkItems;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkItems;
using WorkItem = Cylon.Domain.WorkItems.WorkItem;
using WorkItemId = Cylon.Domain.WorkItems.WorkItemId;
using DomainWorkItemStatus = Cylon.Domain.WorkItems.WorkItemStatus;
using Cylon.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;
using System.Collections.Concurrent;
using System.Data.Common;

namespace Cylon.Tests.Application.WorkItems;

public sealed class WorkItemQueryTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task GetWorkItemQuery_AfterDatabaseRecreation_ReturnsAllPersistedFields()
    {
        var parentId = Id(1);
        var dependencyId = Id(2);
        var itemId = Id(3);
        var createdAt = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);
        var updatedAt = createdAt.AddMinutes(5);
        var item = NewItem(
            itemId,
            createdAt,
            parentId: parentId,
            title: "Work item",
            description: "Persisted details",
            kind: WorkItemKind.Implementation,
            dependencies: [new WorkItemId(dependencyId)],
            criteria: [new VerificationCriterion
            {
                Id = Id(4),
                Description = "Run the focused tests",
                VerificationMethod = VerificationMethod.Automated,
                VerificationHint = "Use the application test project."
            }]
        );

        using (var provider = CreateProvider())
        {
            await SeedAsync(provider, NewItem(parentId, createdAt), NewItem(dependencyId, createdAt), item);
            await MarkReadyAsync(provider, itemId, updatedAt);
        }

        using var recreatedProvider = CreateProvider();
        using var scope = recreatedProvider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
            .GetAsync<GetWorkItemQuery, WorkItemReadModel>(new(itemId));

        Assert.True(result.IsSuccess);
        Assert.Equal(itemId, result.Value!.Id);
        Assert.Equal(parentId, result.Value.ParentId);
        Assert.Equal("Work item", result.Value.Title);
        Assert.Equal("Persisted details", result.Value.Description);
        Assert.Equal(2, result.Value.Version);
        Assert.Equal(WorkItemStatus.Ready, result.Value.Status);
        Assert.Equal(WorkItemKind.Implementation, result.Value.Kind);
        Assert.Equal(new[] { dependencyId }, result.Value.Dependencies);
        var criterion = Assert.Single(result.Value.VerificationCriteria);
        Assert.Equal(Id(4), criterion.Id);
        Assert.Equal("Run the focused tests", criterion.Description);
        Assert.Equal(VerificationMethod.Automated, criterion.VerificationMethod);
        Assert.Equal("Use the application test project.", criterion.VerificationHint);
        Assert.Equal(createdAt, result.Value.CreatedAt);
        Assert.Equal(updatedAt, result.Value.UpdatedAt);
        Assert.Null(result.Value.CurrentExecutionId);
        Assert.Equal(0, result.Value.AttemptCount);

        var page = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
            .GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(new());
        Assert.True(page.IsSuccess);
        Assert.Equivalent(result.Value, Assert.Single(page.Value!.Items, item => item.Id == itemId), strict: true);
    }

    [Fact]
    public async Task GetWorkItemQuery_WhenItemDoesNotExist_ReturnsNotFound()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
            .GetAsync<GetWorkItemQuery, WorkItemReadModel>(new(Id(10)));

        Assert.True(result.IsFailure);
        Assert.IsType<NotFoundError>(result.Error);
    }

    [Fact]
    public async Task ListWorkItemsQuery_WhenDatabaseIsEmpty_ReturnsEmptyPageMetadata()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
            .GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(new());

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value!.Page);
        Assert.Equal(25, result.Value.PageSize);
        Assert.Equal(0, result.Value.TotalCount);
        Assert.Equal(0, result.Value.TotalPages);
        Assert.Empty(result.Value.Items);
    }

    [Fact]
    public async Task ListWorkItemsQuery_ReturnsStablePagesAndFilteredTotals()
    {
        var createdAt = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);
        var parentId = Id(11);
        using var provider = CreateProvider();
        await SeedAsync(
            provider,
            NewItem(parentId, createdAt),
            NewItem(Id(12), createdAt.AddMinutes(1), WorkItemKind.Discovery, parentId),
            NewItem(Id(13), createdAt.AddMinutes(1), WorkItemKind.Discovery, parentId),
            NewItem(Id(14), createdAt.AddMinutes(2), WorkItemKind.Implementation)
        );
        await MarkReadyAsync(provider, Id(12), createdAt.AddMinutes(3));
        await MarkReadyAsync(provider, Id(13), createdAt.AddMinutes(3));
        await MarkReadyAsync(provider, Id(14), createdAt.AddMinutes(3));
        using var scope = provider.CreateScope();
        var queryBus = scope.ServiceProvider.GetRequiredService<IQueryBus>();

        var firstPage = await queryBus.GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(
            new(Page: 1, PageSize: 2)
        );
        var secondPage = await queryBus.GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(
            new(Page: 2, PageSize: 2)
        );
        var filtered = await queryBus.GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(
            new(Page: 1, PageSize: 1, Status: WorkItemStatus.Ready, Kind: WorkItemKind.Discovery,
                ParentId: parentId)
        );
        var filteredSecondPage = await queryBus.GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(
            new(Page: 2, PageSize: 1, Status: WorkItemStatus.Ready, Kind: WorkItemKind.Discovery,
                ParentId: parentId)
        );
        var outOfRange = await queryBus.GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(
            new(Page: 3, PageSize: 2)
        );

        Assert.True(firstPage.IsSuccess);
        Assert.Equal(1, firstPage.Value!.Page);
        Assert.Equal(2, firstPage.Value.PageSize);
        Assert.Equal(4, firstPage.Value!.TotalCount);
        Assert.Equal(2, firstPage.Value.TotalPages);
        Assert.Equal(new[] { Id(14), Id(13) }, firstPage.Value.Items.Select(item => item.Id));
        Assert.True(secondPage.IsSuccess);
        Assert.Equal(new[] { Id(12), parentId }, secondPage.Value!.Items.Select(item => item.Id));
        Assert.True(filtered.IsSuccess);
        Assert.Equal(2, filtered.Value!.TotalCount);
        Assert.Equal(2, filtered.Value.TotalPages);
        Assert.Equal(new[] { Id(13) }, filtered.Value.Items.Select(item => item.Id));
        Assert.True(filteredSecondPage.IsSuccess);
        Assert.Equal(new[] { Id(12) }, filteredSecondPage.Value!.Items.Select(item => item.Id));
        Assert.True(outOfRange.IsSuccess);
        Assert.Empty(outOfRange.Value!.Items);
        Assert.Equal(4, outOfRange.Value.TotalCount);
        Assert.Equal(2, outOfRange.Value.TotalPages);
    }

    [Fact]
    public async Task ListWorkItemsQuery_ExecutesFiltersOrderingAndPagingInSqlite()
    {
        using var commandLog = new SqliteCommandLog();
        using var provider = CreateProvider(commandLog);
        await SeedAsync(provider,
            NewItem(Id(51), new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.FromHours(2))),
            NewItem(Id(52), new DateTimeOffset(2026, 11, 8, 10, 30, 0, TimeSpan.Zero)),
            NewItem(Id(53), new DateTimeOffset(2026, 11, 8, 11, 0, 0, TimeSpan.FromHours(2)),
                WorkItemKind.Discovery));
        using var scope = provider.CreateScope();

        var result = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
            .GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(
                new(Page: 1, PageSize: 1, Kind: WorkItemKind.General));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.TotalCount);
        Assert.Equal(Id(52), Assert.Single(result.Value.Items).Id);
        var queries = commandLog.Commands.Where(command => command.Contains("work_items", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(queries, command => command.Contains("json_extract", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(queries, command =>
            command.Contains("json_extract", StringComparison.OrdinalIgnoreCase)
            && command.Contains("julianday", StringComparison.OrdinalIgnoreCase)
            && command.Contains("COLLATE BINARY", StringComparison.OrdinalIgnoreCase)
            && command.Contains("LIMIT", StringComparison.OrdinalIgnoreCase)
            && command.Contains("OFFSET", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ListWorkItemsQuery_WithInvalidCriteria_ReturnsValidationError()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var queryBus = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        ListWorkItemsQuery[] invalidQueries =
        [
            new(Page: 0),
            new(PageSize: 0),
            new(PageSize: 101),
            new(Status: (WorkItemStatus)999),
            new(Kind: (WorkItemKind)999),
            new(ParentId: Guid.Empty),
            new(Page: int.MaxValue, PageSize: 2)
        ];

        foreach (var query in invalidQueries)
        {
            var result = await queryBus.GetAsync<ListWorkItemsQuery, PagedResponse<WorkItemReadModel>>(query);
            Assert.True(result.IsFailure);
            Assert.IsType<ValidationError>(result.Error);
        }
    }

    private ServiceProvider CreateProvider(IInterceptor? interceptor = null)
    {
        var services = new ServiceCollection();
        services.AddApplicationFrameworkServices();
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(UnitOfWorkMiddleware<,>));
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(DispatchEventsMiddleware<,>));
        services.AddCommandHandlersFromAssembly(typeof(MarkWorkItemReadyHandler).Assembly);
        services.AddQueryHandlersFromAssembly(typeof(GetWorkItemHandler).Assembly);
        if (interceptor is not null)
            services.AddSingleton(interceptor);
        services.AddSqlitePersistence(_database.Path);
        return services.BuildServiceProvider();
    }

    private static async Task SeedAsync(ServiceProvider provider, params WorkItem[] items)
    {
        using var scope = provider.CreateScope();
        var workItemStore = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var result = await unitOfWork.ExecuteAsync(_ =>
        {
            foreach (var item in items)
            {
                var addResult = workItemStore.Add(item);
                if (addResult.IsFailure)
                    return Task.FromResult(addResult);
            }

            return Task.FromResult(Result<Unit>.Success(Unit.Value));
        });
        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    private static async Task MarkReadyAsync(ServiceProvider provider, Guid itemId, DateTimeOffset now)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<MarkWorkItemReadyCommand, WorkItemIdResponse>(
                new(
                    itemId,
                    new MutationContext(Id(20), now)
                )
            );
        Assert.True(result.IsSuccess, result.Error?.Message);
    }

    private static WorkItem NewItem(
        Guid id,
        DateTimeOffset createdAt,
        WorkItemKind kind = WorkItemKind.General,
        Guid? parentId = null,
        string title = "Title",
        string description = "Description",
        WorkItemId[]? dependencies = null,
        VerificationCriterion[]? criteria = null
    ) =>
        WorkItem.New(
            new WorkItemId(id),
            parentId is null ? null : new WorkItemId(parentId.Value),
            title,
            description,
            1,
            DomainWorkItemStatus.Backlog,
            kind.ToDomain(),
            dependencies ?? [],
            (criteria ?? []).Select(criterion => criterion.ToDomain()!).ToArray(),
            createdAt,
            null,
            null,
            0
        ).Value!;

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");

    private sealed class SqliteCommandLog : DbCommandInterceptor, IDisposable
    {
        private readonly ConcurrentQueue<string> _commands = new();

        public IReadOnlyCollection<string> Commands => _commands.ToArray();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            _commands.Enqueue(command.CommandText);
            return result;
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result)
        {
            _commands.Enqueue(command.CommandText);
            return result;
        }

        public void Dispose() { }
    }
}
