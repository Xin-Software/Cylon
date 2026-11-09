using Cylon.Application.Auditing;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Plans;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;
using ContractMutationContext = Cylon.Application.Contracts.MutationContext;
using DomainPlanStatus = Cylon.Domain.Plans.PlanStatus;

namespace Cylon.Tests.Application.Plans;

public sealed class PlanCommandTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task Commands_EnforceVersionsAndRevisions_AndAuditOnlyCommittedChanges()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var actorId = new Guid("11111111-1111-4111-8111-111111111111");
        var now = DateTimeOffset.UtcNow;
        var actor = WorkActor.New(new WorkActorId(actorId), WorkActorKind.Human, "Browser", null, 1, true).Value!;
        var actorAdded = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
            Task.FromResult(services.GetRequiredService<IStore<WorkActor, WorkActorId>>().Add(actor)));
        Assert.True(actorAdded.IsSuccess);
        var bus = services.GetRequiredService<ICommandBus>();

        var created = await bus.SendAsync<CreatePlanCommand, PlanIdResponse>(
            new CreatePlanCommand("Plan", "Original", new ContractMutationContext(actorId, now)));
        Assert.True(created.IsSuccess);
        var planId = created.Value!.Id;

        var changed = await bus.SendAsync<SetPlanTitleCommand, PlanIdResponse>(
            new SetPlanTitleCommand(planId, "Updated", 1,
                new ContractMutationContext(actorId, now.AddSeconds(1)), 1));
        Assert.True(changed.IsSuccess);

        var noOp = await bus.SendAsync<SetPlanTitleCommand, PlanIdResponse>(
            new SetPlanTitleCommand(planId, "Updated", 2,
                new ContractMutationContext(actorId, now.AddSeconds(2)), 2));
        Assert.True(noOp.IsSuccess);

        var agreed = await bus.SendAsync<AgreePlanCommand, PlanIdResponse>(
            new AgreePlanCommand(planId, 2,
                new ContractMutationContext(actorId, now.AddSeconds(3)), 2));
        Assert.True(agreed.IsSuccess);

        var staleVersion = await bus.SendAsync<SetPlanBodyCommand, PlanIdResponse>(
            new SetPlanBodyCommand(planId, "Wrong", 2,
                new ContractMutationContext(actorId, now.AddSeconds(4)), 2));
        Assert.IsType<ConcurrencyError>(staleVersion.Error);

        var staleRevision = await bus.SendAsync<SetPlanBodyCommand, PlanIdResponse>(
            new SetPlanBodyCommand(planId, "Wrong", 1,
                new ContractMutationContext(actorId, now.AddSeconds(4)), 3));
        Assert.IsType<ValidationError>(staleRevision.Error);

        var plan = (await services.GetRequiredService<IStore<Plan, PlanId>>()
            .LoadAsync(new PlanId(planId))).Value!;
        Assert.Equal("Updated", plan.Title);
        Assert.Equal("Original", plan.Body);
        Assert.Equal(3, plan.Version);
        Assert.Equal(2, plan.Revision);
        Assert.Equal(DomainPlanStatus.Agreed, plan.Status);
        var entries = await services.GetRequiredService<IAuditLog>().ReadAsync(planId);
        Assert.Equal(3, entries.Count);
        Assert.Equal(new[] { "PlanCreated", "PlanTitleChanged", "PlanAgreed" },
            entries.Select(entry => entry.EventType.Split('.').Last()).ToArray());
    }

    [Fact]
    public async Task Create_AuditFailureRollsBackThePlan()
    {
        using var provider = CreateProvider(services =>
        {
            services.AddScoped<FailingAuditLog>();
            services.AddScoped<IAuditLog>(sp => sp.GetRequiredService<FailingAuditLog>());
        });
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var failureLog = services.GetRequiredService<FailingAuditLog>();
        var command = new CreatePlanCommand("Plan", "Body",
            new ContractMutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow));

        var result = await services.GetRequiredService<ICommandBus>()
            .SendAsync<CreatePlanCommand, PlanIdResponse>(command);

        Assert.True(result.IsFailure);
        Assert.NotNull(failureLog.AggregateId);
        Assert.True((await services.GetRequiredService<IStore<Plan, PlanId>>()
            .LoadAsync(new PlanId(failureLog.AggregateId!.Value))).IsFailure);
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var sql = connection.CreateCommand();
        sql.CommandText = "SELECT COUNT(*) FROM audit_entries";
        Assert.Equal(0L, sql.ExecuteScalar());
    }

    private ServiceProvider CreateProvider(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSqlitePersistence(_database.Path);
        services.AddApplicationFrameworkServices();
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(UnitOfWorkMiddleware<,>));
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(DispatchEventsMiddleware<,>));
        services        .AddCommandHandlersFromAssembly(typeof(CreatePlanHandler).Assembly)
        .AddQueryHandlersFromAssembly(typeof(GetPlanHandler).Assembly)
        .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private sealed class FailingAuditLog : IAuditLog
    {
        public Guid? AggregateId { get; private set; }

        public Task<Result<Unit>> AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default)
        {
            AggregateId = entry.AggregateId;
            return Task.FromResult(Error.Validation("Audit failed.").ToFailureResult<Unit>());
        }

        public Task<IReadOnlyList<AuditEntry>> ReadAsync(Guid aggregateId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);

        public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);
    }
}
