using System.Text.Json;
using Cylon.Application.Auditing;
using Cylon.Application.WorkItems;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Domain;
using Cylon.Domain.WorkItems;
using MutationContext = Cylon.Application.Contracts.MutationContext;
using WorkItemKind = Cylon.Application.Contracts.WorkItems.WorkItemKind;
using Cylon.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.WorkItems;

public sealed class CreateWorkItemCommandTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();
    [Fact]
    public async Task SendAsync_CreateCommand_CommitsAggregateAndAuditEntry()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var command = NewCommand("Create");
        var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();

        var result = await bus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(command);

        Assert.True(result.IsSuccess);
        var item = (await scope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(new WorkItemId(result.Value!.Id))).Value!;
        var entries = await scope.ServiceProvider
            .GetRequiredService<IAuditLog>()
            .ReadAsync(item.Id.Value);

        Assert.Equal(command.Title, item.Title);
        Assert.Null(item.PlanId);
        var entry = Assert.Single(entries);
        Assert.Equal(item.Id.Value, entry.AggregateId);
        Assert.Equal(nameof(WorkItem), entry.AggregateType);
        Assert.Equal(item.Version, entry.AggregateVersion);
        Assert.Equal(command.Context.ActorId, entry.ActorId!.Value.Value);
        Assert.Equal(command.Context.Now, entry.OccurredAtUtc);
        Assert.Equal(typeof(WorkItemCreated).FullName, entry.EventType);
        Assert.Equal(1, entry.SchemaVersion);
        Assert.Contains("\"Title\":\"Create\"", entry.SerializedPayload);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("11111111-1111-4111-8111-111111111111")]
    public async Task SendAsync_WithOptionalPlanId_CommitsIdentityToStorageReadsAndAudit(string? value)
    {
        var planId = value is null ? (Guid?)null : Guid.Parse(value);
        using (var provider = CreateProvider())
        using (var scope = provider.CreateScope())
        {
            var command = NewCommand("Plan item") with { PlanId = planId };
            var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
                .SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(command);
            Assert.True(result.IsSuccess);
        }

        using var recreatedProvider = CreateProvider();
        using var readScope = recreatedProvider.CreateScope();
        var entry = Assert.Single(await readScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
        var item = await readScope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(new WorkItemId(entry.AggregateId));
        Assert.True(item.IsSuccess);
        Assert.Equal(planId, item.Value!.PlanId?.Value);
        var read = await new GetWorkItemHandler(
            readScope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>())
            .HandleAsync(new GetWorkItemQuery(entry.AggregateId));
        Assert.True(read.IsSuccess);
        Assert.Equal(planId, read.Value!.PlanId);
        using var audit = JsonDocument.Parse(entry.SerializedPayload);
        var auditPlanId = audit.RootElement.GetProperty("PlanId");
        Assert.Equal(planId, auditPlanId.ValueKind == JsonValueKind.Null
            ? null
            : auditPlanId.GetProperty("Value").GetGuid());
    }

    [Fact]
    public async Task SendAsync_WithEmptyPlanId_RejectsWithoutWrites()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var command = NewCommand("Rejected") with { PlanId = Guid.Empty };

        var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(command);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        var page = await new ListWorkItemsHandler(
            scope.ServiceProvider.GetRequiredService<IWorkItemReadStore>())
            .HandleAsync(new ListWorkItemsQuery());
        Assert.True(page.IsSuccess);
        Assert.Empty(page.Value!.Items);
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task SendAsync_AuditAppendFailure_RollsBackCreatedAggregate()
    {
        using var provider = CreateProvider(services =>
        {
            services.AddScoped<AuditFailureState>();
            services.AddScoped<IAuditLog, FailingAuditLog>();
        });
        using var scope = provider.CreateScope();
        var state = scope.ServiceProvider.GetRequiredService<AuditFailureState>();
        var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();

        var result = await bus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(NewCommand("Fail"));

        Assert.True(result.IsFailure);
        Assert.NotNull(state.AggregateId);
        Assert.True(
            (await scope.ServiceProvider
                .GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .LoadAsync(new WorkItemId(state.AggregateId!.Value))).IsFailure
        );
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task SendAsync_LaterEventHandlerFailure_RollsBackAuditAndClearsSinkForNextCommand()
    {
        using var provider = CreateProvider(services =>
        {
            services.AddScoped<OneTimeFailureState>();
            services.AddKeyedScoped<IEventHandler, FailOnceAfterAuditHandler>(typeof(Event));
        });
        using var scope = provider.CreateScope();
        var state = scope.ServiceProvider.GetRequiredService<OneTimeFailureState>();
        var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var auditLog = scope.ServiceProvider.GetRequiredService<IAuditLog>();

        var failed = await bus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(NewCommand("First"));
        var succeeded = await bus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(NewCommand("Second"));

        Assert.True(failed.IsFailure);
        Assert.True(succeeded.IsSuccess);
        Assert.Equal(2, state.AggregateIds.Count);
        Assert.True((await store.LoadAsync(new WorkItemId(state.AggregateIds[0]))).IsFailure);
        Assert.True((await store.LoadAsync(new WorkItemId(state.AggregateIds[1]))).IsSuccess);
        var entry = Assert.Single(await auditLog.ReadAllAsync());
        Assert.Equal(state.AggregateIds[1], entry.AggregateId);
    }

    [Fact]
    public async Task SendAsync_CancellationAfterAuditAppend_RollsBackAggregateAndAuditEntry()
    {
        using var cancellation = new CancellationTokenSource();
        using var provider = CreateProvider(services =>
        {
            services.AddSingleton(cancellation);
            services.AddScoped<AggregateCapture>();
            services.AddKeyedScoped<IEventHandler, CancelAfterAuditHandler>(typeof(Event));
        });
        using var scope = provider.CreateScope();
        var capture = scope.ServiceProvider.GetRequiredService<AggregateCapture>();
        var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await bus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(
                NewCommand("Cancel"),
                cancellation.Token
            )
        );

        Assert.NotNull(capture.AggregateId);
        Assert.True(
            (await scope.ServiceProvider
                .GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .LoadAsync(new WorkItemId(capture.AggregateId!.Value))).IsFailure
        );
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task SendAsync_EventHandlerException_RollsBackAggregateAndAuditEntry()
    {
        using var provider = CreateProvider(services =>
        {
            services.AddScoped<AggregateCapture>();
            services.AddKeyedScoped<IEventHandler, ThrowAfterAuditHandler>(typeof(Event));
        });
        using var scope = provider.CreateScope();
        var capture = scope.ServiceProvider.GetRequiredService<AggregateCapture>();
        var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await bus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(NewCommand("Throw"))
        );

        Assert.NotNull(capture.AggregateId);
        Assert.True(
            (await scope.ServiceProvider
                .GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .LoadAsync(new WorkItemId(capture.AggregateId!.Value))).IsFailure
        );
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task SendAsync_NestedCreateCommand_CommitsWithinOuterTransaction()
    {
        using var provider = CreateProvider(services =>
            services.AddScoped<ICommandHandler<NestedCreateCommand, WorkItemIdResponse>, NestedCreateHandler>()
        );
        using var scope = provider.CreateScope();
        var command = new NestedCreateCommand(NewCommand("Nested"));
        var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();

        var result = await bus.SendAsync<NestedCreateCommand, WorkItemIdResponse>(command);

        Assert.True(result.IsSuccess);
        Assert.True(
            (await scope.ServiceProvider
                .GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .LoadAsync(new WorkItemId(result.Value!.Id))).IsSuccess
        );
        Assert.Single(await scope.ServiceProvider
            .GetRequiredService<IAuditLog>()
            .ReadAllAsync());
    }

    [Fact]
    public async Task SendAsync_ConcurrentCreates_CommitBothAggregatesAndAuditEntries()
    {
        using var provider = CreateProvider();

        async Task<Result<WorkItemIdResponse>> CreateAsync(string title)
        {
            using var scope = provider.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ICommandBus>()
                .SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(NewCommand(title));
        }

        var results = await Task.WhenAll(CreateAsync("One"), CreateAsync("Two"));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        using var auditScope = provider.CreateScope();
        Assert.Equal(
            2,
            (await auditScope.ServiceProvider
                .GetRequiredService<IAuditLog>()
                .ReadAllAsync()).Count
        );
    }

    private ServiceProvider CreateProvider(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddApplicationFrameworkServices();
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(UnitOfWorkMiddleware<,>));
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(DispatchEventsMiddleware<,>));
        services.AddCommandHandlersFromAssembly(typeof(CreateWorkItemHandler).Assembly);
        services.AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        services.AddSqlitePersistence(_database.Path);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static CreateWorkItemCommand NewCommand(string title) =>
        new(
            title,
            "Description",
            WorkItemKind.General,
            new MutationContext(
                Guid.NewGuid(),
                new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero)
            )
        );

    private sealed class AuditFailureState
    {
        public Guid? AggregateId { get; set; }
    }

    private sealed class FailingAuditLog(AuditFailureState state) : IAuditLog
    {
        public Task<Result<Unit>> AppendAsync(
            AuditEntry entry,
            CancellationToken cancellationToken = default
        )
        {
            state.AggregateId = entry.AggregateId;
            return Task.FromResult(Result<Unit>.Failure(new Error("Audit append failed.")));
        }

        public Task<IReadOnlyList<AuditEntry>> ReadAsync(
            Guid aggregateId,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<AuditEntry>>([]);

        public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<AuditEntry>>([]);
    }

    private sealed class OneTimeFailureState
    {
        public List<Guid> AggregateIds { get; } = [];
        public bool Failed { get; set; }
    }

    private sealed class FailOnceAfterAuditHandler(
        OneTimeFailureState state,
        IEventSink eventSink
    ) : IEventHandler<Event>
    {
        public Task<Result<Unit>> HandleAsync(
            Event @event,
            CancellationToken cancellationToken = default
        )
        {
            state.AggregateIds.Add(((WorkDomainEvent)@event).AggregateId);
            if (state.Failed)
                return Task.FromResult(Result<Unit>.Success(Unit.Value));

            state.Failed = true;
            eventSink.Add(@event);
            return Task.FromResult(Result<Unit>.Failure(new Error("Later handler failed.")));
        }
    }

    private sealed class AggregateCapture
    {
        public Guid? AggregateId { get; set; }
    }

    private sealed class CancelAfterAuditHandler(
        AggregateCapture capture,
        CancellationTokenSource cancellation
    ) : IEventHandler<Event>
    {
        public Task<Result<Unit>> HandleAsync(
            Event @event,
            CancellationToken cancellationToken = default
        )
        {
            capture.AggregateId = ((WorkDomainEvent)@event).AggregateId;
            cancellation.Cancel();
            return Task.FromResult(Result<Unit>.Success(Unit.Value));
        }
    }

    private sealed class ThrowAfterAuditHandler(AggregateCapture capture) : IEventHandler<Event>
    {
        public Task<Result<Unit>> HandleAsync(
            Event @event,
            CancellationToken cancellationToken = default
        )
        {
            capture.AggregateId = ((WorkDomainEvent)@event).AggregateId;
            throw new InvalidOperationException("Handler failed.");
        }
    }

    private sealed record NestedCreateCommand(CreateWorkItemCommand Create)
        : ICommand<WorkItemIdResponse>;

    private sealed class NestedCreateHandler(ICommandBus commandBus)
        : ICommandHandler<NestedCreateCommand, WorkItemIdResponse>
    {
        public Task<Result<WorkItemIdResponse>> HandleAsync(
            NestedCreateCommand command,
            CancellationToken cancellationToken = default
        ) => commandBus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(
            command.Create,
            cancellationToken
        );
    }
}
