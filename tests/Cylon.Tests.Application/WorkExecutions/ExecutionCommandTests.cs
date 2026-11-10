using Cylon.Application.Auditing;
using Cylon.Application;
using Cylon.Application.WorkActors;
using Cylon.Application.WorkExecutions;
using Cylon.Application.WorkItems;
using CreateAgentProfileCommand = Cylon.Application.Contracts.WorkActors.CreateAgentProfileCommand;
using CreateWorkActorCommand = Cylon.Application.Contracts.WorkActors.CreateWorkActorCommand;
using CompleteWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.CompleteWorkExecutionCommand;
using ContractMutationContext = Cylon.Application.Contracts.MutationContext;
using DomainMutationContext = Cylon.Domain.MutationContext;
using DomainWorkExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;
using ContractWorkExecutionOutcome = Cylon.Application.Contracts.WorkExecutions.WorkExecutionOutcome;
using StartWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.StartWorkExecutionCommand;
using AgentProfileIdResponse = Cylon.Application.Contracts.WorkActors.AgentProfileIdResponse;
using WorkActorIdResponse = Cylon.Application.Contracts.WorkActors.WorkActorIdResponse;
using WorkExecutionIdResponse = Cylon.Application.Contracts.WorkExecutions.WorkExecutionIdResponse;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.WorkExecutions;

public sealed class ExecutionCommandTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private static readonly DomainMutationContext Provisioning = new(
        new WorkActorId(Guid.NewGuid()), new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task Commands_PersistExactModelAndBothTrails_AfterReopen()
    {
        WorkItemId itemId;
        WorkActorId actorId;
        WorkExecutionId executionId;
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var services = scope.ServiceProvider;
            (itemId, actorId) = await Seed(services);
            var bus = services.GetRequiredService<ICommandBus>();
            var context = Provisioning with { ActorId = actorId, Now = Provisioning.Now.AddMinutes(1) };
            var start = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, " actual provider ", " actual model ", ContractContext(context)));
            Assert.True(start.IsSuccess, start.Error?.ToString());
            executionId = new WorkExecutionId(start.ToValueOrThrow().Id);
            var complete = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, executionId.Value, DomainWorkExecutionOutcome.Failed.ToContract(), "Summary",
                    ContractContext(context with { Now = context.Now.AddMinutes(1) })));
            Assert.True(complete.IsSuccess, complete.Error?.ToString());
        }

        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        var sp = reopenedScope.ServiceProvider;
        var execution = (await sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>().LoadAsync(executionId)).Value!;
        var item = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(itemId)).Value!;
        Assert.Equal(" actual provider ", execution.Provider);
        Assert.Equal(" actual model ", execution.Model);
        Assert.Null(execution.LegacyExecutorId);
        Assert.Equal(AttributionKind.Agent, execution.StartAttribution.Kind);
        Assert.Equal(DomainWorkExecutionOutcome.Failed, execution.Outcome);
        Assert.Equal(2, execution.Version);
        Assert.Equal(WorkItemStatus.AwaitingReview, item.Status);
        Assert.Equal(executionId, item.CurrentExecutionId);
        Assert.Equal(1, item.AttemptCount);
        var audit = sp.GetRequiredService<IAuditLog>();
        var executionTrail = await audit.ReadAsync(executionId.Value);
        Assert.Equal(2, executionTrail.Count);
        Assert.Equal(typeof(WorkExecutionStarted).FullName, executionTrail[0].EventType);
        Assert.Equal(typeof(WorkExecutionCompleted).FullName, executionTrail[1].EventType);
        Assert.All(executionTrail, entry =>
        {
            Assert.Null(entry.ActorId);
            Assert.Equal(AttributionKind.Agent, entry.Attribution.Kind);
        });
        Assert.Equal([1, 2], executionTrail.Select(entry => entry.AggregateVersion));
        Assert.Equal(Provisioning.Now.AddMinutes(1), executionTrail[0].OccurredAtUtc);
        Assert.Equal(Provisioning.Now.AddMinutes(2), executionTrail[1].OccurredAtUtc);
        Assert.Contains("\"Provider\":\" actual provider \"", executionTrail[0].SerializedPayload);
        Assert.Contains("\"Summary\":\"Summary\"", executionTrail[1].SerializedPayload);
        var itemTrail = await audit.ReadAsync(itemId.Value);
        Assert.Equal(2, itemTrail.Count);
        Assert.Equal(typeof(WorkItemExecutionStarted).FullName, itemTrail[0].EventType);
        Assert.Equal(typeof(WorkItemExecutionCompleted).FullName, itemTrail[1].EventType);
        Assert.Equal([3, 4], itemTrail.Select(entry => entry.AggregateVersion));
        Assert.Single(await audit.ReadAsync(actorId.Value));
        var actor = (await sp.GetRequiredService<IStore<WorkActor, WorkActorId>>().LoadAsync(actorId)).Value!;
        var profile = (await sp.GetRequiredService<IStore<AgentProfile, AgentProfileId>>().LoadAsync(actor.ProfileId!.Value)).Value!;
        Assert.Equal("default-model", profile.Model);
        Assert.Single(await audit.ReadAsync(profile.Id.Value));
    }

    [Fact]
    public async Task Start_LegacyActorContext_ReturnsValidation()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var (itemId, _) = await Seed(scope.ServiceProvider);
        var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, "provider", "model", LegacyContext(Provisioning)));
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAsync(itemId.Value));
    }

    [Fact]
    public async Task Completion_InvalidContractOutcome_PreservesExecutionAndAudit()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (itemId, actorId) = await Seed(sp);
        var context = Provisioning with { ActorId = actorId, Now = Provisioning.Now.AddMinutes(1) };
        var bus = sp.GetRequiredService<ICommandBus>();
        var start = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, "provider", "model", ContractContext(context)));
        Assert.True(start.IsSuccess);
        var executionId = new WorkExecutionId(start.ToValueOrThrow().Id);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();

        var complete = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, executionId.Value, (ContractWorkExecutionOutcome)100, "Summary",
                ContractContext(context with { Now = context.Now.AddMinutes(1) })));

        Assert.True(complete.IsFailure);
        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.False((await sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
            .LoadAsync(executionId)).Value!.IsCompleted);
        Assert.Equal(WorkItemStatus.InProgress,
            (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(itemId)).Value!.Status);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CommandFailure_RollsBackExecutionItemAndAudit_AndAllowsRetry(bool complete, bool appendFailure)
    {
        using var provider = Provider(services =>
        {
            services.AddScoped<FailureState>();
            services.AddKeyedScoped<IEventHandler, LaterFailureHandler>(typeof(Event));
        });
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (itemId, actorId) = await Seed(sp);
        var bus = sp.GetRequiredService<ICommandBus>();
        var context = Provisioning with { ActorId = actorId, Now = Provisioning.Now.AddMinutes(1) };
        WorkExecutionId executionId = default;
        if (complete)
        {
            var start = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, "provider", "model", ContractContext(context)));
            Assert.True(start.IsSuccess);
            executionId = new WorkExecutionId(start.ToValueOrThrow().Id);
            context = context with { Now = context.Now.AddMinutes(1) };
        }
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        var state = sp.GetRequiredService<FailureState>();
        state.Enabled = !appendFailure;
        if (appendFailure)
            Sql("""
                CREATE TRIGGER injected_append_failure BEFORE INSERT ON audit_entries
                WHEN NEW.event_type LIKE '%WorkItemExecution%'
                BEGIN SELECT RAISE(ABORT, 'Injected append failure'); END;
                """);
        async Task<Result<WorkExecutionIdResponse>> Send() => complete
            ? await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, executionId.Value, DomainWorkExecutionOutcome.Succeeded.ToContract(), "Completed",
                    ContractContext(context)))
            : await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, "provider", "model", ContractContext(context)));

        if (appendFailure)
            await Assert.ThrowsAsync<SqliteException>(async () => await Send());
        else
            Assert.True((await Send()).IsFailure);
        var item = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(itemId)).Value!;
        Assert.Equal(complete ? WorkItemStatus.InProgress : WorkItemStatus.Ready, item.Status);
        Assert.Equal(before, await audit.ReadAllAsync());
        if (complete)
            Assert.False((await sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>().LoadAsync(executionId)).Value!.IsCompleted);
        else
            Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_executions"));
        if (appendFailure)
            Sql("DROP TRIGGER injected_append_failure");
        state.Enabled = false;
        Assert.True((await Send()).IsSuccess);
        Assert.Equal(before.Count + 2, (await audit.ReadAllAsync()).Count);
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_executions"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commands_InactiveLegacyActor_DoesNotPreventCallerStartOrCompletion(bool complete)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (itemId, actorId) = await Seed(sp);
        var bus = sp.GetRequiredService<ICommandBus>();
        var context = Provisioning with { ActorId = actorId, Now = Provisioning.Now.AddMinutes(1) };
        var executionId = complete
            ? new WorkExecutionId((await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, "provider", "model", ContractContext(context)))).ToValueOrThrow().Id)
            : default;
        var actors = sp.GetRequiredService<IStore<WorkActor, WorkActorId>>();
        Assert.True((await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            var actor = (await actors.LoadAsync(actorId, ct)).Value!;
            Assert.True(actor.Deactivate(context).IsSuccess);
            return await actors.SaveAsync(actor, ct);
        })).IsSuccess);
        var result = complete
            ? await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, executionId.Value, DomainWorkExecutionOutcome.Succeeded.ToContract(), "Summary",
                    ContractContext(context)))
            : await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, "provider", "model", ContractContext(context)));
        Assert.True(result.IsSuccess, result.Error?.ToString());
    }

    [Fact]
    public async Task Completion_ExecutionSaveFails_RollsBackItemExecutionAndAudit()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (itemId, _) = await Seed(sp);
        var bus = sp.GetRequiredService<ICommandBus>();
        var context = ContractContext(Provisioning with { Now = Provisioning.Now.AddMinutes(1) });
        var start = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, "provider", "model", context));
        Assert.True(start.IsSuccess);
        var executionId = new WorkExecutionId(start.Value!.Id);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        Sql("""
            CREATE TRIGGER injected_execution_save_failure BEFORE UPDATE ON work_executions
            BEGIN SELECT RAISE(ABORT, 'Injected execution save failure'); END;
            """);

        await Assert.ThrowsAsync<SqliteException>(async () =>
            await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, executionId.Value, ContractWorkExecutionOutcome.Succeeded, "Summary", context)));

        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.Equal(WorkItemStatus.InProgress,
            (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(itemId)).Value!.Status);
        Assert.False((await sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
            .LoadAsync(executionId)).Value!.IsCompleted);
    }

    [Fact]
    public async Task Store_RejectsDuplicatesDetachedInstancesAndStaleSaves_AndAllowsRepeatedSave()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (itemId, actorId) = await Seed(sp);
        var context = Provisioning with { ActorId = actorId, Now = Provisioning.Now.AddMinutes(1) };
        var bus = sp.GetRequiredService<ICommandBus>();
        var id = new WorkExecutionId((await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, "provider", "model", ContractContext(context)))).ToValueOrThrow().Id);
        var store = sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>();
        var execution = (await store.LoadAsync(id)).Value!;
        var stale = (await store.LoadAsync(id)).Value!;
        var copy = WorkExecution.New(execution.Id, execution.WorkItemId, execution.StartAttribution,
            execution.AttemptNumber, execution.Provider, execution.Model, execution.Version, execution.StartedAt,
            null, null, null, null).Value!;
        var unit = sp.GetRequiredService<IUnitOfWork>();
        Assert.True((await store.SaveAsync(execution)).IsFailure);
        await unit.ExecuteAsync(async ct =>
        {
            Assert.True(store.Add(copy).IsFailure);
            var duplicateAttempt = WorkExecution.New(new WorkExecutionId(Guid.NewGuid()), execution.WorkItemId,
                execution.StartAttribution, execution.AttemptNumber, execution.Provider,
                execution.Model, 1, execution.StartedAt, null, null, null, null).Value!;
            Assert.True(store.Add(duplicateAttempt).IsFailure);
            Assert.True((await store.SaveAsync(copy, ct)).IsFailure);
            Assert.True((await store.SaveAsync(execution, ct)).IsSuccess);
            return Result<Unit>.Success();
        });
        using (var otherScope = provider.CreateScope())
        {
            var other = otherScope.ServiceProvider;
            await other.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
            {
                Assert.True((await other.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
                    .SaveAsync(execution, ct)).IsFailure);
                return Result<Unit>.Success();
            });
        }
        var complete = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, id.Value, DomainWorkExecutionOutcome.Succeeded.ToContract(), "Summary",
                ContractContext(context with { Now = context.Now.AddMinutes(1) })));
        Assert.True(complete.IsSuccess);
        await unit.ExecuteAsync(async ct =>
        {
            Assert.True((await store.SaveAsync(stale, ct)).IsFailure);
            var completed = (await store.LoadAsync(id, ct)).Value!;
            Assert.True((await store.SaveAsync(completed, ct)).IsSuccess);
            Assert.True((await store.SaveAsync(completed, ct)).IsSuccess);
            return Result<Unit>.Success();
        });
        Assert.Equal(2, (await sp.GetRequiredService<IAuditLog>().ReadAsync(id.Value)).Count);
    }

    [Fact]
    public async Task CompletedExecution_RejectsSqlUpdateDeleteAndReplacement()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (itemId, actorId) = await Seed(sp);
        var context = Provisioning with { ActorId = actorId, Now = Provisioning.Now.AddMinutes(1) };
        var bus = sp.GetRequiredService<ICommandBus>();
        var id = new WorkExecutionId((await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, "provider", "model", ContractContext(context)))).ToValueOrThrow().Id);
        Assert.True((await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, id.Value, DomainWorkExecutionOutcome.Succeeded.ToContract(), "Summary",
                ContractContext(context)))).IsSuccess);
        Assert.Throws<SqliteException>(() => Sql("UPDATE work_executions SET payload = '{}'"));
        Assert.Throws<SqliteException>(() => Sql("UPDATE work_executions SET completed = 0"));
        Assert.Throws<SqliteException>(() => Sql("DELETE FROM work_executions"));
        Assert.Throws<SqliteException>(() => Sql("""
            INSERT OR REPLACE INTO work_executions SELECT id, version, work_item_id, executor_id, attempt_number, completed, payload
            FROM work_executions
            """));
        Assert.Throws<SqliteException>(() => Sql("""
            INSERT OR REPLACE INTO work_executions SELECT 'replacement', version, work_item_id, executor_id, attempt_number, completed, payload
            FROM work_executions
            """));
        Assert.Equal("Summary", (await sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>().LoadAsync(id)).Value!.Summary);
        Assert.True((await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, id.Value, DomainWorkExecutionOutcome.Failed.ToContract(), "Changed",
                ContractContext(context)))).IsFailure);
    }

    [Fact]
    public async Task Store_RollbackDiscardsSaveProvenance_AndDoesNotShareMutableExecution()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (itemId, actorId) = await Seed(sp);
        var context = Provisioning with { ActorId = actorId, Now = Provisioning.Now.AddMinutes(1) };
        var id = new WorkExecutionId((await sp.GetRequiredService<ICommandBus>()
            .SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, "provider", "model", ContractContext(context)))).ToValueOrThrow().Id);
        var executions = sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>();
        var items = sp.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var execution = (await executions.LoadAsync(id)).Value!;
        var item = (await items.LoadAsync(itemId)).Value!;
        var unit = sp.GetRequiredService<IUnitOfWork>();
        var result = await unit.ExecuteAsync(async ct =>
        {
            Assert.True(item.CompleteExecution(execution, DomainWorkExecutionOutcome.Failed, "Failed",
                ContractContext(context).ToDomain()).IsSuccess);
            Assert.True((await items.SaveAsync(item, ct)).IsSuccess);
            Assert.True((await executions.SaveAsync(execution, ct)).IsSuccess);
            Assert.True((await executions.SaveAsync(execution, ct)).IsSuccess);
            return Error.Validation("Rollback after saved completion.").ToFailureResult<Unit>();
        });
        Assert.True(result.IsFailure);
        Assert.False((await executions.LoadAsync(id)).Value!.IsCompleted);
        Assert.Equal(WorkItemStatus.InProgress, (await items.LoadAsync(itemId)).Value!.Status);
        Assert.True((await unit.ExecuteAsync(async ct =>
        {
            Assert.True((await items.SaveAsync(item, ct)).IsSuccess);
            return await executions.SaveAsync(execution, ct);
        })).IsSuccess);
        Assert.True((await executions.LoadAsync(id)).Value!.IsCompleted);
    }

    [Fact]
    public async Task Start_LoadsAuthoritativeDependencies_AndRejectsUnfinishedDependency()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (_, actorId) = await Seed(sp);
        var dependency = WorkItemMutations.Create(null, "Dependency", "Description", WorkItemKind.General,
            [], [], new WorkItemDependencyGraph([]), Provisioning).Value!.Item1;
        var item = WorkItemMutations.Create(null, "Dependent", "Description", WorkItemKind.General,
            [dependency.Id], [], new WorkItemDependencyGraph([dependency]), Provisioning).Value!.Item1;
        var store = sp.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var unit = sp.GetRequiredService<IUnitOfWork>();
        await unit.ExecuteAsync(ct =>
        {
            Assert.True(store.Add(dependency).IsSuccess);
            return Task.FromResult(store.Add(item));
        });
        await unit.ExecuteAsync(async ct =>
        {
            var loaded = (await store.LoadAsync(item.Id, ct)).Value!;
            Assert.True(loaded.MarkReady(Provisioning).IsSuccess);
            return await store.SaveAsync(loaded, ct);
        });
        var result = await sp.GetRequiredService<ICommandBus>().SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Id.Value, "provider", "model", ContractContext(Provisioning with { ActorId = actorId })));
        Assert.True(result.IsFailure);
        Assert.Equal(WorkItemStatus.Ready, (await store.LoadAsync(item.Id)).Value!.Status);
        Assert.Empty(await sp.GetRequiredService<IAuditLog>().ReadAsync(item.Id.Value));
    }

    [Fact]
    public async Task HumanStart_RequiresNoModel_AndDifferentAgentCanComplete()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (itemId, _) = await Seed(sp);
        var bus = sp.GetRequiredService<ICommandBus>();
        var context = Cylon.Application.Contracts.MutationContext.ForCaller(
            new(Cylon.Application.Contracts.AttributionKind.Human, "Human starter",
                Cylon.Application.Contracts.AttributionSource.Caller), Provisioning.Now.AddMinutes(1));
        Assert.True((await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, "provider", "model", context))).IsFailure);
        var start = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, null, null, context));
        Assert.True(start.IsSuccess);
        var executionId = new WorkExecutionId(start.ToValueOrThrow().Id);
        Assert.True((await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId.Value, executionId.Value, DomainWorkExecutionOutcome.Succeeded.ToContract(), "Summary",
                ContractContext(Provisioning with { Now = context.Now })))).IsSuccess);
        var execution = (await sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>().LoadAsync(executionId)).Value!;
        Assert.Equal(AttributionKind.Human, execution.StartAttribution.Kind);
        Assert.Equal(AttributionKind.Agent, execution.CompletionAttribution!.Kind);
        Assert.Null(execution.LegacyExecutorKind);
        Assert.Null(execution.Provider);
        Assert.Null(execution.Model);
    }

    [Fact]
    public async Task ProvisioningCommands_RollBackFactoryAggregatesAndAuditOnLaterFailure()
    {
        using var provider = Provider(services =>
        {
            services.AddScoped<FailureState>();
            services.AddKeyedScoped<IEventHandler, LaterFailureHandler>(typeof(Event));
        });
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var bus = sp.GetRequiredService<ICommandBus>();
        var state = sp.GetRequiredService<FailureState>();
        state.Enabled = true;
        Assert.True((await bus.SendAsync<CreateAgentProfileCommand, AgentProfileIdResponse>(
            new("Profile", "provider", "model", LegacyContext(Provisioning)))).IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM agent_profiles"));
        Assert.Empty(await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
        state.Enabled = false;
        var profile = await bus.SendAsync<CreateAgentProfileCommand, AgentProfileIdResponse>(
            new("Profile", "provider", "model", LegacyContext(Provisioning)));
        Assert.True(profile.IsSuccess);
        Assert.NotEqual(Guid.Empty, profile.ToValueOrThrow().Id);
        state.Enabled = true;
        Assert.True((await bus.SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(
            new("Actor", profile.ToValueOrThrow().Id, LegacyContext(Provisioning)))).IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
        Assert.Single(await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
        state.Enabled = false;
        var actor = await bus.SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(
            new("Actor", profile.ToValueOrThrow().Id, LegacyContext(Provisioning)));
        Assert.True(actor.IsSuccess);
        Assert.NotEqual(Guid.Empty, actor.ToValueOrThrow().Id);
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_actors"));
        Assert.Equal(2, (await sp.GetRequiredService<IAuditLog>().ReadAllAsync()).Count);
    }

    private object? Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private sealed class FailureState
    {
        public bool Enabled { get; set; }
    }

    private sealed class LaterFailureHandler(FailureState state) : IEventHandler<Event>
    {
        public Task<Result<Unit>> HandleAsync(Event @event, CancellationToken cancellationToken = default) =>
            Task.FromResult(state.Enabled
                ? Error.Validation("Injected later handler failure.").ToFailureResult<Unit>()
                : Result<Unit>.Success());
    }

    private ServiceProvider Provider(Action<IServiceCollection>? configure = null)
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

    private static async Task<(WorkItemId, WorkActorId)> Seed(IServiceProvider services)
    {
        var bus = services.GetRequiredService<ICommandBus>();
        var profile = await bus.SendAsync<CreateAgentProfileCommand, AgentProfileIdResponse>(
            new("Agent", "default-provider", "default-model", LegacyContext(Provisioning)));
        Assert.True(profile.IsSuccess);
        var actor = await bus.SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(
            new("Executor", profile.ToValueOrThrow().Id, LegacyContext(Provisioning)));
        Assert.True(actor.IsSuccess);
        var item = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [], [], new WorkItemDependencyGraph([]), Provisioning).Value!.Item1;
        await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct =>
        {
            var store = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
            return Task.FromResult(store.Add(item));
        });
        await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            var store = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
            var loaded = (await store.LoadAsync(item.Id, ct)).Value!;
            var ready = loaded.MarkReady(Provisioning);
            Assert.True(ready.IsSuccess);
            return await store.SaveAsync(loaded, ct);
        });
        return (item.Id, new WorkActorId(actor.ToValueOrThrow().Id));
    }

    private static ContractMutationContext ContractContext(DomainMutationContext context) =>
        ContractMutationContext.ForCaller(
            new(Cylon.Application.Contracts.AttributionKind.Agent, "Execution caller",
                Cylon.Application.Contracts.AttributionSource.Caller), context.Now);

    private static ContractMutationContext LegacyContext(DomainMutationContext context) =>
        new(context.ActorId.Value, context.Now);
}
