using Cylon.Application.Auditing;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Plans;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;
using DomainAttributionKind = Cylon.Domain.AttributionKind;
using DomainCallerAttribution = Cylon.Domain.CallerAttribution;
using DomainMutationContext = Cylon.Domain.MutationContext;
using ContractMutationContext = Cylon.Application.Contracts.MutationContext;
using DomainPlanStatus = Cylon.Domain.Plans.PlanStatus;
using ContractAttributionKind = Cylon.Application.Contracts.AttributionKind;
using ContractAttributionSource = Cylon.Application.Contracts.AttributionSource;
using ContractCallerAttribution = Cylon.Application.Contracts.CallerAttribution;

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
    public async Task LegacyChecklistJsonHydratesThroughWriteAndReadStores()
    {
        using var provider = CreateProvider();
        const string planId = "11111111-1111-4111-8111-111111111111";
        const string itemId = "22222222-2222-4222-8222-222222222222";
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IStore<Plan, PlanId>>();
        var id = new PlanId(Guid.Parse(planId));
        Assert.IsType<NotFoundError>((await store.LoadAsync(id)).Error);

        using (var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO plans (id, version, payload) VALUES ($id, 1, $payload)";
            command.Parameters.AddWithValue("$id", planId);
            command.Parameters.AddWithValue("$payload", $$"""
                {
                  "Id": {"Value": "{{planId}}"},
                  "Title": "Original plan",
                  "Body": "Original body",
                  "Checklist": [{"Id": {"Value": "{{itemId}}"}, "Text": "Verify the plan", "IsChecked": true}],
                  "Status": 10,
                  "Version": 1,
                  "Revision": 1,
                  "CreatedAt": "2026-11-09T00:00:00+00:00"
                }
                """);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        var plan = (await store.LoadAsync(id)).ToValueOrThrow();
        var item = Assert.Single(plan.Checklist);
        Assert.Equal(Guid.Parse(itemId), item.Id.Value);
        Assert.Equal("Verify the plan", item.Text);
        Assert.True(item.IsChecked);

        var page = (await services.GetRequiredService<IPlanReadStore>()
            .ReadPageAsync(0, 10, null)).ToValueOrThrow();
        var readItem = Assert.Single(Assert.Single(page.Items).Checklist);
        Assert.Equal(item.Id.Value, readItem.Id);
        Assert.Equal(item.Text, readItem.Text);
        Assert.Equal(item.IsChecked, readItem.IsChecked);
    }

    [Theory]
    [InlineData(DomainAttributionKind.Human, "human caller")]
    [InlineData(DomainAttributionKind.Agent, "agent caller")]
    public async Task CallerAgreement_RoundTripsAttributionWithoutActorRegistration(
        DomainAttributionKind kind, string label)
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var planId = new Guid("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
        var createdAt = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var plan = Plan.New(new PlanId(planId), "Plan", "Body", [], DomainPlanStatus.Draft,
            1, 1, null, null, null, createdAt, null).Value!;
        var store = services.GetRequiredService<IStore<Plan, PlanId>>();
        var added = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            _ => Task.FromResult(store.Add(plan)));
        Assert.True(added.IsSuccess);

        var attribution = DomainCallerAttribution.CreateCaller(kind, label).Value!;
        var context = DomainMutationContext.ForCaller(attribution, createdAt.AddMinutes(1));
        var agreement = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async cancellationToken =>
        {
            var loaded = await store.LoadAsync(plan.Id, cancellationToken);
            if (!loaded.IsSuccessGetValue(out var loadedPlan))
                return loaded.Error.ToFailureResult<Unit>();
            var result = loadedPlan.Agree(plan.Revision, context);
            if (result.IsFailure)
                return result.Error.ToFailureResult<Unit>();
            return await store.SaveAsync(loadedPlan, cancellationToken);
        });

        Assert.True(agreement.IsSuccess);
        var read = await services.GetRequiredService<IPlanReadStore>()
            .ReadPageAsync(0, 10, Cylon.Application.Contracts.Plans.PlanStatus.Agreed);
        var readPlan = Assert.Single(read.Value!.Items);
        Assert.Equal(planId, readPlan.Id);
        Assert.Equal(2, readPlan.Version);
        Assert.Equal(1, readPlan.Revision);
        Assert.Equal(1, readPlan.AgreedRevision);
        Assert.Equal(createdAt.AddMinutes(1), readPlan.AgreedAt);
        Assert.Null(readPlan.AgreedBy);
        Assert.Equal(
            new ContractCallerAttribution((ContractAttributionKind)kind, label, ContractAttributionSource.Caller),
            readPlan.AgreementAttribution);

        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM work_actors";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Theory]
    [InlineData(ContractAttributionKind.Human, "human caller")]
    [InlineData(ContractAttributionKind.Agent, "agent caller")]
    public async Task DecisionCommands_UseCallerAttributionWithoutActors(
        ContractAttributionKind kind, string label)
    {
        using var provider = CreateProvider(
            services => services.RemoveAll<IStore<WorkActor, WorkActorId>>());
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var id = Guid.NewGuid();
        var store = services.GetRequiredService<IStore<Plan, PlanId>>();
        var plan = Plan.New(new PlanId(id), "Plan", "Body", [], DomainPlanStatus.Draft,
            1, 1, null, null, null, now, null).Value!;
        Assert.True((await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            _ => Task.FromResult(store.Add(plan)))).IsSuccess);
        var attribution = new ContractCallerAttribution(kind, label, ContractAttributionSource.Caller);
        var context = ContractMutationContext.ForCaller(attribution, now.AddMinutes(1));
        var bus = services.GetRequiredService<ICommandBus>();

        var staleVersion = await bus.SendAsync<AgreePlanCommand, PlanIdResponse>(
            new(id, 1, context, 2));
        Assert.IsType<ConcurrencyError>(staleVersion.Error);
        var staleRevision = await bus.SendAsync<AgreePlanCommand, PlanIdResponse>(
            new(id, 2, context, 1));
        Assert.IsType<ValidationError>(staleRevision.Error);

        Assert.True((await bus.SendAsync<AgreePlanCommand, PlanIdResponse>(new(id, 1, context, 1))).IsSuccess);
        var read = (await new GetPlanHandler(store).HandleAsync(new(id))).Value!;
        Assert.Equal(attribution, read.AgreementAttribution);
        Assert.Null(read.AgreedBy);
        Assert.Equal(now.AddMinutes(1), read.AgreedAt);
        Assert.Equal(2, read.Version);
        Assert.Equal(1, read.AgreedRevision);

        Assert.IsType<ConcurrencyError>((await bus.SendAsync<WithdrawPlanAgreementCommand, PlanIdResponse>(
            new(id, 1, context, 1))).Error);
        Assert.IsType<ValidationError>((await bus.SendAsync<WithdrawPlanAgreementCommand, PlanIdResponse>(
            new(id, 2, context, 2))).Error);
        var withdrawalContext = ContractMutationContext.ForCaller(attribution, now.AddMinutes(2));
        Assert.True((await bus.SendAsync<WithdrawPlanAgreementCommand, PlanIdResponse>(
            new(id, 1, withdrawalContext, 2))).IsSuccess);
        read = (await new GetPlanHandler(store).HandleAsync(new(id))).Value!;
        Assert.Equal(3, read.Version);
        Assert.Equal(1, read.Revision);
        Assert.Null(read.AgreementAttribution);
        Assert.Null(read.AgreedRevision);
        var entries = await services.GetRequiredService<IAuditLog>().ReadAsync(id);
        Assert.Equal(new[] { "PlanAgreed", "PlanAgreementWithdrawn" },
            entries.Select(entry => entry.EventType.Split('.').Last()));
        Assert.All(entries, entry =>
        {
            Assert.Null(entry.ActorId);
            Assert.Equal((DomainAttributionKind)kind, entry.Attribution.Kind);
            Assert.Equal(label, entry.Attribution.Label);
        });
        Assert.Equal(new[] { now.AddMinutes(1), now.AddMinutes(2) },
            entries.Select(entry => entry.OccurredAtUtc));
    }

    [Fact]
    public async Task DecisionCommands_LegacyContextPreservesIdWithoutInferringCaller()
    {
        using var provider = CreateProvider(
            services => services.RemoveAll<IStore<WorkActor, WorkActorId>>());
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var id = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var plan = Plan.New(new PlanId(id), "Plan", "Body", [], DomainPlanStatus.Draft,
            1, 1, null, null, null, now, null).Value!;
        var store = services.GetRequiredService<IStore<Plan, PlanId>>();
        Assert.True((await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            _ => Task.FromResult(store.Add(plan)))).IsSuccess);
        var bus = services.GetRequiredService<ICommandBus>();
        var context = new ContractMutationContext(actorId, now.AddMinutes(1));

        Assert.True((await bus.SendAsync<AgreePlanCommand, PlanIdResponse>(new(id, 1, context, 1))).IsSuccess);
        var read = (await new GetPlanHandler(store).HandleAsync(new(id))).Value!;
        Assert.Equal(actorId, read.AgreedBy);
        Assert.Equal(new ContractCallerAttribution(
            ContractAttributionKind.Unknown, null, ContractAttributionSource.Legacy), read.AgreementAttribution);
        Assert.True((await bus.SendAsync<WithdrawPlanAgreementCommand, PlanIdResponse>(
            new(id, 1, context, 2))).IsSuccess);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecisionCommands_AuditFailureRollsBackState(bool withdraw)
    {
        using var provider = CreateProvider(services =>
        {
            services.AddScoped<FailingAuditLog>();
            services.AddScoped<IAuditLog>(sp => sp.GetRequiredService<FailingAuditLog>());
        });
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var id = Guid.NewGuid();
        var plan = Plan.New(new PlanId(id), "Plan", "Body", [], DomainPlanStatus.Draft,
            1, 1, null, null, null, now, null).Value!;
        var caller = DomainCallerAttribution.CreateCaller(DomainAttributionKind.Agent, "agent").Value!;
        var store = services.GetRequiredService<IStore<Plan, PlanId>>();
        Assert.True((await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            _ => Task.FromResult(store.Add(plan)))).IsSuccess);
        if (withdraw)
        {
            var seeded = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async cancellationToken =>
            {
                var loaded = (await store.LoadAsync(new PlanId(id), cancellationToken)).Value!;
                var agreement = loaded.Agree(1, DomainMutationContext.ForCaller(caller, now.AddMinutes(1)));
                if (agreement.IsFailure)
                    return agreement.Error.ToFailureResult<Unit>();
                return await store.SaveAsync(loaded, cancellationToken);
            });
            Assert.True(seeded.IsSuccess);
        }
        var expectedVersion = withdraw ? 2 : 1;
        var context = ContractMutationContext.ForCaller(
            new ContractCallerAttribution(ContractAttributionKind.Agent, "agent", ContractAttributionSource.Caller),
            now.AddMinutes(2));
        var bus = services.GetRequiredService<ICommandBus>();
        var result = withdraw
            ? await bus.SendAsync<WithdrawPlanAgreementCommand, PlanIdResponse>(new(id, 1, context, expectedVersion))
            : await bus.SendAsync<AgreePlanCommand, PlanIdResponse>(new(id, 1, context, expectedVersion));

        Assert.True(result.IsFailure);
        Assert.Equal(id, services.GetRequiredService<FailingAuditLog>().AggregateId);
        var persisted = (await store.LoadAsync(new PlanId(id))).Value!;
        Assert.Equal(expectedVersion, persisted.Version);
        Assert.Equal(withdraw ? DomainPlanStatus.Agreed : DomainPlanStatus.Draft, persisted.Status);
        Assert.Equal(withdraw ? caller : null, persisted.AgreementAttribution);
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
