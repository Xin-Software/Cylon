using Cylon.Application.Auditing;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Infrastructure;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Persistence;

public sealed class SqliteUnitOfWorkTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();
    [Fact]
    public async Task ExecuteAsync_SuccessfulOperation_CommitsAggregateAndAuditEntry()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var item = NewWorkItem();
        var auditEntry = NewAuditEntry(item.Id.Value);
        var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var auditLog = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var result = await unitOfWork.ExecuteAsync(async cancellationToken =>
        {
            Assert.True(store.Add(item).IsSuccess);
            Assert.True((await auditLog.AppendAsync(auditEntry, cancellationToken)).IsSuccess);
            return Result<Unit>.Success(Unit.Value);
        });

        Assert.True(result.IsSuccess);
        Assert.True((await store.LoadAsync(item.Id)).IsSuccess);
        Assert.Equal([auditEntry], await auditLog.ReadAllAsync());
    }

    [Fact]
    public async Task ExecuteAsync_FailedOperation_RollsBackAggregateAndAuditEntry()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var item = NewWorkItem();
        var auditEntry = NewAuditEntry(item.Id.Value);
        var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var auditLog = scope.ServiceProvider.GetRequiredService<IAuditLog>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var result = await unitOfWork.ExecuteAsync(async cancellationToken =>
        {
            Assert.True(store.Add(item).IsSuccess);
            Assert.True((await auditLog.AppendAsync(auditEntry, cancellationToken)).IsSuccess);
            return Result<Unit>.Failure(new Error("rollback"));
        });

        Assert.True(result.IsFailure);
        Assert.True((await store.LoadAsync(item.Id)).IsFailure);
        Assert.Empty(await auditLog.ReadAllAsync());
    }

    [Fact]
    public async Task Store_LoadedAndStagedAggregates_DoNotExposeMutableReferences()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var dependency = NewWorkItem();
        await AddAsync(provider, dependency);
        var item = NewWorkItem([dependency.Id]);
        var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        await AddAsync(provider, item);

        var loaded = (await store.LoadAsync(item.Id)).Value!;
        loaded.Dependencies[0] = new WorkItemId(Guid.NewGuid());
        Assert.Equal(dependency.Id, (await store.LoadAsync(item.Id)).Value!.Dependencies[0]);

        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var failedMutation = await unitOfWork.ExecuteAsync(async cancellationToken =>
        {
            var result = await store.LoadAsync(item.Id, cancellationToken);
            var editable = result.Value!;
            var mutation = editable.SetTitle(
                "Changed",
                new MutationContext(
                    new WorkActorId(Guid.NewGuid()),
                    new DateTimeOffset(2026, 11, 8, 13, 0, 0, TimeSpan.Zero)
                )
            );
            Assert.True(mutation.IsSuccess);
            Assert.True((await store.SaveAsync(editable, cancellationToken)).IsSuccess);
            return Result<Unit>.Failure(new Error("rollback"));
        });

        Assert.True(failedMutation.IsFailure);
        Assert.Equal("Title", (await store.LoadAsync(item.Id)).Value!.Title);
    }

    [Fact]
    public async Task Store_SaveStaleLoadedInstance_RejectsAndPreservesNewerState()
    {
        using var provider = CreateProvider();
        using var staleScope = provider.CreateScope();
        using var currentScope = provider.CreateScope();
        var item = NewWorkItem();
        await AddAsync(provider, item);

        var stale = (await staleScope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        var current = (await currentScope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.True(current.SetTitle("Newer", Context()).IsSuccess);
        Assert.True((await SaveAsync(currentScope.ServiceProvider, current)).IsSuccess);

        Assert.True(stale.SetTitle("Stale", Context()).IsSuccess);
        var staleSave = await SaveAsync(staleScope.ServiceProvider, stale);

        Assert.True(staleSave.IsFailure);
        Assert.IsType<ConcurrencyError>(staleSave.Error);
        var persisted = (await currentScope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.Equal("Newer", persisted.Title);
        Assert.Equal(2, persisted.Version);
    }

    [Fact]
    public async Task Store_ConcurrentSavesFromStaleCopies_OnlyOneCanCommit()
    {
        using var provider = CreateProvider();
        using var firstScope = provider.CreateScope();
        using var secondScope = provider.CreateScope();
        var item = NewWorkItem();
        await AddAsync(provider, item);
        var first = (await firstScope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        var second = (await secondScope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.True(first.SetTitle("First", Context()).IsSuccess);
        Assert.True(second.SetTitle("Second", Context()).IsSuccess);
        using var start = new ManualResetEventSlim();

        async Task<Result<Unit>> SaveWhenReadyAsync(IServiceProvider services, WorkItem candidate)
        {
            start.Wait();
            return await SaveAsync(services, candidate);
        }

        var firstSave = Task.Run(() => SaveWhenReadyAsync(firstScope.ServiceProvider, first));
        var secondSave = Task.Run(() => SaveWhenReadyAsync(secondScope.ServiceProvider, second));
        start.Set();
        var results = await Task.WhenAll(firstSave, secondSave);

        Assert.Single(results, result => result.IsSuccess);
        Assert.Single(results, result => result.IsFailure);
        var persisted = (await firstScope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.Equal(2, persisted.Version);
        Assert.Contains(persisted.Title, new[] { "First", "Second" });
    }

    [Fact]
    public async Task Store_SaveWorkItemCreatedByRehydration_RejectsForgedTerminalState()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var item = NewWorkItem();
        await AddAsync(provider, item);
        var forged = WorkItem.New(
            item.Id,
            item.ParentId,
            item.Title,
            item.Description,
            item.Version + 1,
            WorkItemStatus.Done,
            item.Kind,
            item.Dependencies,
            item.VerificationCriteria,
            item.CreatedAt,
            new DateTimeOffset(2026, 11, 8, 13, 0, 0, TimeSpan.Zero),
            null,
            0
        ).Value!;

        var save = await SaveAsync(scope.ServiceProvider, forged);

        Assert.True(save.IsFailure);
        var persisted = (await scope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.Equal(WorkItemStatus.Backlog, persisted.Status);
        Assert.Equal(1, persisted.Version);
    }

    [Fact]
    public async Task Store_SaveDependencyCycleRejectedByAuthoritativeGraph()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var first = NewWorkItem();
        var second = NewWorkItem();
        await AddAsync(provider, first);
        await AddAsync(provider, second);
        var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var firstLoaded = (await store.LoadAsync(first.Id)).Value!;
        var secondLoaded = (await store.LoadAsync(second.Id)).Value!;

        Assert.True(
            firstLoaded.SetDependencies(
                [second.Id],
                new WorkItemDependencyGraph([secondLoaded]),
                Context()
            ).IsSuccess
        );
        Assert.True((await SaveAsync(scope.ServiceProvider, firstLoaded)).IsSuccess);

        var secondAfterFirst = (await store.LoadAsync(second.Id)).Value!;
        var firstAfterSave = (await store.LoadAsync(first.Id)).Value!;
        Assert.True(
            secondAfterFirst.SetDependencies(
                [first.Id],
                new WorkItemDependencyGraph([secondAfterFirst, NewWorkItemWithId(first.Id)]),
                Context()
            ).IsSuccess
        );
        Assert.True((await SaveAsync(scope.ServiceProvider, secondAfterFirst)).IsFailure);

        var persistedSecond = (await store.LoadAsync(second.Id)).Value!;
        Assert.Empty(persistedSecond.Dependencies);
        Assert.Empty(persistedSecond.VerificationCriteria);
        Assert.Equal(1, persistedSecond.Version);
        Assert.Single(firstAfterSave.Dependencies);
    }

    [Fact]
    public async Task Store_SaveUnchangedLoadedInstance_SucceedsWithoutVersionChange()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var item = NewWorkItem();
        await AddAsync(provider, item);
        var loaded = (await scope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;

        var save = await SaveAsync(scope.ServiceProvider, loaded);

        Assert.True(save.IsSuccess);
        var persisted = (await scope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.Equal(1, persisted.Version);
        Assert.Equal(item.Title, persisted.Title);
    }

    [Fact]
    public async Task Store_SaveRolledBackLoadedInstance_CanBeSavedAgain()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var item = NewWorkItem();
        await AddAsync(provider, item);
        var loaded = (await scope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.True(loaded.SetTitle("Changed", Context()).IsSuccess);

        var failed = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
            .ExecuteAsync(async cancellationToken =>
            {
                var save = await scope.ServiceProvider
                    .GetRequiredService<IStore<WorkItem, WorkItemId>>()
                    .SaveAsync(loaded, cancellationToken);
                Assert.True(save.IsSuccess);
                return Result<Unit>.Failure(new Error("rollback"));
            });

        Assert.True(failed.IsFailure);
        Assert.True((await SaveAsync(scope.ServiceProvider, loaded)).IsSuccess);
        var persisted = (await scope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.Equal("Changed", persisted.Title);
        Assert.Equal(2, persisted.Version);
    }

    [Fact]
    public async Task Store_RepeatedSavesInOneUnitOfWork_KeepOneVersionIncrement()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var item = NewWorkItem();
        await AddAsync(provider, item);
        var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var loaded = (await store.LoadAsync(item.Id)).Value!;

        var result = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
            .ExecuteAsync(async cancellationToken =>
            {
                Assert.True(loaded.SetTitle("Changed", Context()).IsSuccess);
                Assert.True((await store.SaveAsync(loaded, cancellationToken)).IsSuccess);
                Assert.True(loaded.SetDescription("Changed description", Context()).IsSuccess);
                return await store.SaveAsync(loaded, cancellationToken);
            });

        Assert.True(result.IsSuccess);
        var persisted = (await store.LoadAsync(item.Id)).Value!;
        Assert.Equal("Changed", persisted.Title);
        Assert.Equal("Changed description", persisted.Description);
        Assert.Equal(2, persisted.Version);
    }

    [Fact]
    public async Task Database_ReopenedProvider_PreservesWorkItemAndAudit()
    {
        var dependency = NewWorkItem();
        var item = WorkItem.New(
            new WorkItemId(Guid.NewGuid()), null, "Title 'one'", "Description", 1,
            WorkItemStatus.Backlog, WorkItemKind.General, [dependency.Id],
            [new VerificationCriterion
            {
                Id = new VerificationCriterionId(Guid.NewGuid()),
                Description = "Check",
                VerificationMethod = VerificationMethod.Automated,
                VerificationHint = "Hint"
            }],
            new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero), null, null, 0
        ).Value!;
        var entry = NewAuditEntry(item.Id.Value);
        using (var provider = CreateProvider())
        using (var scope = provider.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            var result = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(async token =>
            {
                Assert.True(store.Add(dependency).IsSuccess);
                Assert.True(store.Add(item).IsSuccess);
                return await audit.AppendAsync(entry, token);
            });
            Assert.True(result.IsSuccess);
        }

        using var reopened = CreateProvider();
        using var reopenedScope = reopened.CreateScope();
        var loaded = await reopenedScope.ServiceProvider
            .GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item.Id);
        Assert.True(loaded.IsSuccess);
        Assert.Equal(item.Title, loaded.Value!.Title);
        Assert.Equal(item.Dependencies, loaded.Value.Dependencies);
        Assert.Equal(item.VerificationCriteria, loaded.Value.VerificationCriteria);
        Assert.Equal([entry], await reopenedScope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Database_LegacyV1Payload_SavesWithoutFalseConcurrencyAndPreservesNoOp(bool rollback)
    {
        using var provider = CreateProvider();
        var item = NewWorkItem();
        await AddAsync(provider, item);
        string legacyPayload;

        using (var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False"))
        {
            connection.Open();
            using var select = connection.CreateCommand();
            select.CommandText = "SELECT payload FROM work_items WHERE id = $id";
            select.Parameters.AddWithValue("$id", item.Id.Value.ToString());
            var payload = JsonNode.Parse((string)select.ExecuteScalar()!)!.AsObject();
            payload.Remove(nameof(WorkItem.CurrentExecutionId));
            payload.Remove(nameof(WorkItem.AttemptCount));
            legacyPayload = payload.ToJsonString();

            using var update = connection.CreateCommand();
            update.CommandText = "UPDATE work_items SET payload = $payload WHERE id = $id";
            update.Parameters.AddWithValue("$id", item.Id.Value.ToString());
            update.Parameters.AddWithValue("$payload", legacyPayload);
            update.ExecuteNonQuery();
        }

        using var scope = provider.CreateScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id);

        Assert.True(loaded.IsSuccess);
        Assert.Null(loaded.Value!.CurrentExecutionId);
        Assert.Equal(0, loaded.Value.AttemptCount);
        var unchanged = await SaveAsync(scope.ServiceProvider, loaded.Value);
        Assert.True(unchanged.IsSuccess, unchanged.Error?.Message);
        Assert.Equal(legacyPayload, ReadPayload());

        Assert.True(loaded.Value.SetTitle("Changed legacy title", Context()).IsSuccess);
        var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        if (rollback)
        {
            var failed = await unitOfWork.ExecuteAsync(async token =>
            {
                var saved = await store.SaveAsync(loaded.Value, token);
                Assert.True(saved.IsSuccess, saved.Error?.Message);
                return Error.Validation("Rollback legacy save.").ToFailureResult<Unit>();
            });
            Assert.True(failed.IsFailure);
            Assert.Equal(legacyPayload, ReadPayload());
        }

        var changed = await unitOfWork.ExecuteAsync(async token =>
        {
            var saved = await store.SaveAsync(loaded.Value, token);
            Assert.True(saved.IsSuccess, saved.Error?.Message);
            return await store.SaveAsync(loaded.Value, token);
        });
        Assert.True(changed.IsSuccess, changed.Error?.Message);

        using var reopened = CreateProvider();
        using var reopenedScope = reopened.CreateScope();
        var persisted = await reopenedScope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id);
        Assert.True(persisted.IsSuccess);
        Assert.Equal("Changed legacy title", persisted.Value!.Title);
        Assert.Equal(2, persisted.Value.Version);
        Assert.Null(persisted.Value.CurrentExecutionId);
        Assert.Equal(0, persisted.Value.AttemptCount);

        string ReadPayload()
        {
            using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT payload FROM work_items WHERE id = $id";
            command.Parameters.AddWithValue("$id", item.Id.Value.ToString());
            return (string)command.ExecuteScalar()!;
        }
    }

    [Fact]
    public async Task Database_LoadSaveRoundTrip_PreservesExecutionMetadata()
    {
        using var provider = CreateProvider();
        var item = NewWorkItem();
        await AddAsync(provider, item);

        var executionId = new WorkExecutionId(Guid.NewGuid());
        var updatedAt = new DateTimeOffset(2026, 11, 8, 13, 0, 0, TimeSpan.Zero);
        var inProgress = WorkItem.New(
            item.Id, item.ParentId, item.Title, item.Description, item.Version + 1,
            WorkItemStatus.InProgress, item.Kind, item.Dependencies, item.VerificationCriteria,
            item.CreatedAt, updatedAt, executionId, 1
        ).Value!;
        var payload = JsonSerializer.Serialize(new
        {
            inProgress.Id,
            inProgress.ParentId,
            inProgress.Title,
            inProgress.Description,
            inProgress.Version,
            inProgress.Status,
            inProgress.Kind,
            inProgress.Dependencies,
            inProgress.VerificationCriteria,
            inProgress.CreatedAt,
            inProgress.UpdatedAt,
            inProgress.CurrentExecutionId,
            inProgress.AttemptCount
        });
        using (var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False"))
        {
            connection.Open();
            using var update = connection.CreateCommand();
            update.CommandText = "UPDATE work_items SET version = $version, payload = $payload WHERE id = $id";
            update.Parameters.AddWithValue("$id", item.Id.Value.ToString());
            update.Parameters.AddWithValue("$version", inProgress.Version);
            update.Parameters.AddWithValue("$payload", payload);
            update.ExecuteNonQuery();
        }

        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var context = new MutationContext(new WorkActorId(Guid.NewGuid()), updatedAt);
        var save = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(async token =>
        {
            var loaded = (await store.LoadAsync(item.Id, token)).Value!;
            Assert.Equal(executionId, loaded.CurrentExecutionId);
            Assert.Equal(1, loaded.AttemptCount);
            Assert.True(loaded.SetTitle("Changed", context).IsFailure);
            Assert.Equal(item.Title, loaded.Title);
            return await store.SaveAsync(loaded, token);
        });

        Assert.True(save.IsSuccess);
        var persisted = (await store.LoadAsync(item.Id)).Value!;
        Assert.Equal(executionId, persisted.CurrentExecutionId);
        Assert.Equal(1, persisted.AttemptCount);
    }

    [Fact]
    public async Task Database_IndependentProviders_RejectConflictingSaves()
    {
        using var first = CreateProvider();
        using var second = CreateProvider();
        using var firstScope = first.CreateScope();
        using var secondScope = second.CreateScope();
        var item = NewWorkItem();
        await AddAsync(firstScope.ServiceProvider, item);
        var firstItem = (await firstScope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        var secondItem = (await secondScope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.True(firstItem.SetTitle("First", Context()).IsSuccess);
        Assert.True(secondItem.SetTitle("Second", Context()).IsSuccess);

        using var start = new ManualResetEventSlim();
        async Task<Result<Unit>> SaveOnThread(IServiceProvider services, WorkItem candidate)
        {
            start.Wait();
            return await SaveAsync(services, candidate);
        }
        var one = Task.Run(() => SaveOnThread(firstScope.ServiceProvider, firstItem));
        var two = Task.Run(() => SaveOnThread(secondScope.ServiceProvider, secondItem));
        start.Set();
        var results = await Task.WhenAll(one, two);

        Assert.Single(results, result => result.IsSuccess);
        Assert.Single(results, result => result.IsFailure);
        var persisted = (await secondScope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).Value!;
        Assert.Equal(2, persisted.Version);
        Assert.Contains(persisted.Title, new[] { "First", "Second" });
    }

    [Fact]
    public async Task Database_RepeatedInitialization_PreservesDataAndEnforcesAppendOnlyAudit()
    {
        var entry = NewAuditEntry(Guid.NewGuid());
        using (var provider = CreateProvider())
        using (var scope = provider.CreateScope())
        {
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            Assert.True((await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
                .ExecuteAsync(token => audit.AppendAsync(entry, token))).IsSuccess);
        }
        using (var provider = CreateProvider())
        using (var scope = provider.CreateScope())
            Assert.Equal([entry], await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _database.Path, ForeignKeys = true, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(12L, command.ExecuteScalar());
        command.CommandText = "UPDATE audit_entries SET payload = 'changed'";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        command.CommandText = "DELETE FROM audit_entries";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        command.CommandText = """
            INSERT OR REPLACE INTO audit_entries
                (sequence, entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id, occurred_at, event_type, schema_version, payload)
            SELECT sequence, 'replacement', aggregate_type, aggregate_id, aggregate_version, actor_id, occurred_at, event_type, schema_version, payload
            FROM audit_entries
            """;
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public async Task ExecuteAsync_CancelledGateWaiter_PreservesActiveOperationAuditEvent()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var unit = services.GetRequiredService<IUnitOfWork>();
        var store = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var audit = services.GetRequiredService<IAuditLog>();
        var sink = services.GetRequiredService<IEventSink>();
        var executionContext = services.GetRequiredService<IUnitOfWorkExecutionContext>();
        var handler = new AuditEventHandler(audit);
        var item = NewWorkItem();
        var created = new WorkItemCreated(item, Context());
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var owner = unit.ExecuteAsync(async token =>
        {
            Assert.True(store.Add(item).IsSuccess);
            sink.Add(created);
            staged.SetResult();
            await resume.Task;
            foreach (var domainEvent in sink.Drain())
                Assert.True((await handler.HandleAsync(domainEvent, token)).IsSuccess);
            return Result<Unit>.Success(Unit.Value);
        });
        await staged.Task;
        Assert.Equal(0, executionContext.Depth);
        using var cancellation = new CancellationTokenSource();
        var waiterEntered = false;
        try
        {
            var waiter = unit.ExecuteAsync(_ =>
            {
                waiterEntered = true;
                return Task.FromResult(Result<Unit>.Success(Unit.Value));
            }, cancellation.Token);
            Assert.False(waiter.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
            Assert.False(waiterEntered);
        }
        finally
        {
            resume.SetResult();
            await owner;
        }

        Assert.True((await owner).IsSuccess);
        Assert.True((await store.LoadAsync(item.Id)).IsSuccess);
        var entry = Assert.Single(await audit.ReadAsync(item.Id.Value));
        Assert.Equal(nameof(WorkItem), entry.AggregateType);
        Assert.Equal(item.Id.Value, entry.AggregateId);
        Assert.Equal(item.Version, entry.AggregateVersion);
        Assert.Equal(created.ActorId, entry.ActorId);
        Assert.Equal(created.OccurredAtUtc, entry.OccurredAtUtc);
        Assert.Equal(typeof(WorkItemCreated).FullName, entry.EventType);
        Assert.Equal(1, entry.SchemaVersion);
        Assert.Equal(JsonSerializer.Serialize(created), entry.SerializedPayload);
    }

    [Fact]
    public async Task ExecuteAsync_IgnoredNestedFailure_RollsBackAndClearsEvents()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var unit = services.GetRequiredService<IUnitOfWork>();
        var store = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var audit = services.GetRequiredService<IAuditLog>();
        var item = NewWorkItem();
        var entry = NewAuditEntry(item.Id.Value);

        var result = await unit.ExecuteAsync(async token =>
        {
            Assert.True(store.Add(item).IsSuccess);
            services.GetRequiredService<IEventSink>().Add(new WorkItemCreated(item, Context()));
            var nested = await unit.ExecuteAsync(async innerToken =>
            {
                Assert.True((await audit.AppendAsync(entry, innerToken)).IsSuccess);
                return Result<Unit>.Failure(new Error("nested failure"));
            }, token);
            Assert.True(nested.IsFailure);
            Assert.Empty(services.GetRequiredService<IEventSink>().Drain());
            services.GetRequiredService<IEventSink>().Add(new WorkItemCreated(item, Context()));
            return Result<Unit>.Success(Unit.Value);
        });

        Assert.True(result.IsFailure);
        Assert.True((await store.LoadAsync(item.Id)).IsFailure);
        Assert.Empty(await audit.ReadAllAsync());
        Assert.Empty(services.GetRequiredService<IEventSink>().Drain());
    }

    [Fact]
    public async Task Store_MissingDependency_IsRejectedAndForeignKeyIsEnforced()
    {
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        var item = NewWorkItem([new WorkItemId(Guid.NewGuid())]);
        var result = await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
            Task.FromResult(scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>().Add(item)));
        Assert.True(result.IsFailure);
        Assert.True((await scope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).IsFailure);

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _database.Path, ForeignKeys = true, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO work_item_dependencies VALUES ($item, $dependency)";
        command.Parameters.AddWithValue("$item", item.Id.Value.ToString());
        command.Parameters.AddWithValue("$dependency", item.Dependencies[0].Value.ToString());
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public void Database_UnknownSchemaVersion_IsRejected()
    {
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _database.Path, Pooling = false
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99";
            command.ExecuteNonQuery();
        }
        using var provider = CreateProvider();
        using var scope = provider.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
    }

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddApplicationFrameworkServices();
        services.AddSqlitePersistence(_database.Path);
        return services.BuildServiceProvider();
    }

    private static async Task AddAsync(IServiceProvider services, WorkItem item)
    {
        var result = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
        {
            var add = services.GetRequiredService<IStore<WorkItem, WorkItemId>>().Add(item);
            return Task.FromResult(add);
        });
        Assert.True(result.IsSuccess);
    }

    private static async Task<Result<Unit>> SaveAsync(IServiceProvider services, WorkItem item) =>
        await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            cancellationToken => services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .SaveAsync(item, cancellationToken)
        );

    private static MutationContext Context() =>
        new(
            new WorkActorId(Guid.NewGuid()),
            new DateTimeOffset(2026, 11, 8, 13, 0, 0, TimeSpan.Zero)
        );

    private static WorkItem NewWorkItem(WorkItemId[]? dependencies = null) =>
        WorkItem.New(
            new WorkItemId(Guid.NewGuid()),
            null,
            "Title",
            "Description",
            1,
            WorkItemStatus.Backlog,
            WorkItemKind.General,
            dependencies ?? [],
            [],
            new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero),
            null,
            null,
            0
        ).Value!;

    private static WorkItem NewWorkItemWithId(WorkItemId id) =>
        WorkItem.New(
            id,
            null,
            "Title",
            "Description",
            1,
            WorkItemStatus.Backlog,
            WorkItemKind.General,
            [],
            [],
            new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero),
            null,
            null,
            0
        ).Value!;

    private static AuditEntry NewAuditEntry(Guid aggregateId) =>
        new(
            Guid.NewGuid(),
            nameof(WorkItem),
            aggregateId,
            1,
            new WorkActorId(Guid.NewGuid()),
            DateTimeOffset.UtcNow,
            "TestEvent",
            1,
            "{}"
        );
}
