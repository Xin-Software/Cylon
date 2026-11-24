using System.Diagnostics;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Domain.Knowledge;
using Cylon.Infrastructure.Knowledge;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;

namespace Cylon.Tests.Application.Knowledge;

public sealed partial class KnowledgeCorpusTests
{
    [Fact]
    public async Task OutboxCapturesCompleteMutationSnapshotsAndExportsIdempotently()
    {
        using var fixture = new WorkspaceFixture();
        var commands = fixture.Commands;
        var target = await fixture.Create("target");
        var source = await fixture.Create("source", [new(target.Id, "requires")]);
        var update = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(source.Id, 1, "changed body", "Updated", "Description", "guidance", ["test"],
                [new("src/test.cs", "line", "Title")], KnowledgeLifecycle.Stable, fixture.Caller));
        Assert.True(update.IsSuccess, update.Error?.ToString());
        var add = await commands.SendAsync<AddKnowledgeConceptRelationshipCommand, KnowledgeRelationshipReadModel>(
            new(source.Id, 2, target.Id, "supports", fixture.Caller));
        Assert.True(add.IsSuccess, add.Error?.ToString());
        var move = await commands.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(source.Id, 3, "concept:moved", fixture.Caller));
        Assert.True(move.IsSuccess, move.Error?.ToString());
        var remove = await commands.SendAsync<RemoveKnowledgeConceptRelationshipCommand, KnowledgeDocumentWriteResponse>(
            new(source.Id, 4, target.Id, "supports", fixture.Caller));
        Assert.True(remove.IsSuccess, remove.Error?.ToString());

        var files = fixture.Export();
        var states = files.Select(f => (f.Id, Event: KnowledgeEventCodec.Decode(f))).Where(e => e.Event.Document.Id == source.Id)
            .OrderBy(e => e.Event.Document.Revision).ToArray();
        Assert.Equal(5, states.Length);
        Assert.Empty(states[0].Event.Parents);
        for (int i = 1; i < states.Length; i++)
            Assert.Equal(states[i - 1].Id, Assert.Single(states[i].Event.Parents));
        var firstEdge = Assert.Single(states[0].Event.Document.Relationships).Edge;
        var added = Assert.Single(states[2].Event.Document.Relationships, e => e.Edge.Relation == "supports").Edge;
        Assert.Equal(add.Value!.Id, added.Id);
        var final = KnowledgeEventReplay.Replay(files).Documents[source.Id];
        Assert.Equal("changed body", final.Markdown);
        Assert.Equal("test", Assert.Single(final.Tags));
        Assert.Equal("src/test.cs", Assert.Single(final.Sources).Resource);
        Assert.Equal("concept:source", Assert.Single(final.Aliases).Reference);
        Assert.Equal(firstEdge.Id, Assert.Single(final.Relationships).Edge.Id);
        Assert.Equal(files.Select(f => f.Id), fixture.Export().Select(f => f.Id));
        Assert.Equal(6L, fixture.Sql("SELECT count(*) FROM knowledge_outbox"));
        Assert.Equal(2L, fixture.Sql("SELECT count(*) FROM knowledge_event_heads"));

        File.WriteAllText(fixture.EventPath(files[0].Id), "modified");
        Assert.Throws<InvalidDataException>(() => fixture.Export());
        Assert.Equal(6L, fixture.Sql("SELECT count(*) FROM knowledge_outbox"));
    }

    [Fact]
    public async Task RelationshipSaveRechecksTargetAndSourceRevisionWithinTheTransaction()
    {
        using var fixture = new WorkspaceFixture();
        var target = await fixture.Create("target");
        var source = await fixture.Create("source");
        var store = fixture.Services.GetRequiredService<IKnowledgeCorpusStore>();
        var unit = fixture.Services.GetRequiredService<IUnitOfWork>();
        var sourceId = new KnowledgeDocumentId(source.Id);
        var prepared = (await store.LoadAsync(sourceId)).Value!;
        var existingTarget = (await store.LoadAsync(new KnowledgeDocumentId(target.Id))).Value!;
        var missingTarget = KnowledgeDocument.New(
            new KnowledgeDocumentId(Guid.NewGuid()),
            KnowledgeReference.Concept("missing").Value!,
            KnowledgeDocumentKind.Concept,
            "body", "missing", "", [], [], "guidance", KnowledgeDocumentLifecycle.Stable,
            1, existingTarget.CreatedAt, null).Value!;
        var now = DateTimeOffset.UtcNow;
        var context = new KnowledgeMutationContext("test", now);
        Assert.True(prepared.ChangeRelationship(1, missingTarget, "supports", true, context).IsSuccess);

        var missing = await unit.ExecuteAsync(ct => store.SaveAsync(prepared, 1, "test", ct));
        Assert.True(missing.IsFailure);
        Assert.Equal(1L, fixture.Sql("SELECT revision FROM knowledge_documents WHERE reference = 'concept:source'"));
        Assert.Equal(2L, fixture.Sql("SELECT count(*) FROM knowledge_outbox"));
        Assert.Equal(0L, fixture.Sql("SELECT count(*) FROM knowledge_edges"));

        prepared = (await store.LoadAsync(sourceId)).Value!;
        Assert.True(prepared.ChangeRelationship(1, existingTarget, "supports", true, context).IsSuccess);
        var added = await fixture.Commands.SendAsync<AddKnowledgeConceptRelationshipCommand, KnowledgeRelationshipReadModel>(
            new(source.Id, 1, target.Id, "supports", fixture.Caller));
        Assert.True(added.IsSuccess, added.Error?.ToString());

        var stale = await unit.ExecuteAsync(ct => store.SaveAsync(prepared, 1, "test", ct));
        Assert.True(stale.IsFailure);
        var duplicate = await fixture.Commands.SendAsync<AddKnowledgeConceptRelationshipCommand, KnowledgeRelationshipReadModel>(
            new(source.Id, 2, target.Id, "supports", fixture.Caller));
        Assert.True(duplicate.IsFailure);
        Assert.Equal(2L, fixture.Sql("SELECT revision FROM knowledge_documents WHERE reference = 'concept:source'"));
        Assert.Equal(3L, fixture.Sql("SELECT count(*) FROM knowledge_outbox"));
        Assert.Equal(1L, fixture.Sql("SELECT count(*) FROM knowledge_edges"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RelationshipOutboxFailureRollsBackEdgeHistoryAndRevision(bool add)
    {
        using var fixture = new WorkspaceFixture();
        var target = await fixture.Create("target");
        var source = await fixture.Create("source", add ? null : [new(target.Id, "supports")]);
        var head = fixture.Sql("SELECT event_id FROM knowledge_event_heads WHERE document_id = '" + source.Id + "'");
        fixture.Sql("CREATE TRIGGER reject_event BEFORE INSERT ON knowledge_outbox BEGIN SELECT RAISE(ABORT,'reject event'); END");

        var error = await Record.ExceptionAsync(async () =>
        {
            if (add)
                Assert.True((await fixture.Commands.SendAsync<AddKnowledgeConceptRelationshipCommand, KnowledgeRelationshipReadModel>(
                    new(source.Id, 1, target.Id, "supports", fixture.Caller))).IsFailure);
            else
                Assert.True((await fixture.Commands.SendAsync<RemoveKnowledgeConceptRelationshipCommand, KnowledgeDocumentWriteResponse>(
                    new(source.Id, 1, target.Id, "supports", fixture.Caller))).IsFailure);
        });
        if (error != null)
            Assert.IsType<SqliteException>(error);
        Assert.Equal(add ? 0L : 1L, fixture.Sql("SELECT count(*) FROM knowledge_edges"));
        Assert.Equal(0L, fixture.Sql("SELECT count(*) FROM knowledge_edge_history"));
        Assert.Equal(1L, fixture.Sql("SELECT revision FROM knowledge_documents WHERE reference = 'concept:source'"));
        Assert.Equal(2L, fixture.Sql("SELECT count(*) FROM knowledge_revisions"));
        Assert.Equal(2L, fixture.Sql("SELECT count(*) FROM knowledge_indexing_jobs WHERE state = 'pending'"));
        Assert.Equal(2L, fixture.Sql("SELECT count(*) FROM knowledge_outbox"));
        Assert.Equal(head, fixture.Sql("SELECT event_id FROM knowledge_event_heads WHERE document_id = '" + source.Id + "'"));
    }

    [Theory]
    [InlineData("knowledge_outbox")]
    [InlineData("knowledge_event_heads")]
    public async Task OutboxInsertionFailureRollsBackProjectionAndHead(string failingTable)
    {
        using var fixture = new WorkspaceFixture();
        var doc = await fixture.Create("atomic");
        var before = fixture.Sql("SELECT event_id FROM knowledge_event_heads");
        fixture.Sql($"CREATE TRIGGER reject_event BEFORE INSERT ON {failingTable} BEGIN SELECT RAISE(ABORT,'reject event'); END");
        var error = await Record.ExceptionAsync(async () =>
        {
            var result = await fixture.Commands.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(doc.Id, 1, "concept:changed", fixture.Caller));
            Assert.True(result.IsFailure);
        });
        if (error != null) Assert.IsType<SqliteException>(error);
        Assert.Equal("concept:atomic", fixture.Sql("SELECT reference FROM knowledge_documents"));
        Assert.Equal(1L, fixture.Sql("SELECT count(*) FROM knowledge_revisions"));
        Assert.Equal(0L, fixture.Sql("SELECT count(*) FROM knowledge_aliases"));
        Assert.Equal(before, fixture.Sql("SELECT event_id FROM knowledge_event_heads"));
        Assert.Equal(1L, fixture.Sql("SELECT count(*) FROM knowledge_outbox"));
    }

    [Fact]
    public async Task OutboxResolutionRequiresEveryForkLeafAndProjectsTheResolutionAtomically()
    {
        using var fixture = new WorkspaceFixture();
        var doc = await fixture.Create("fork");
        var update = await fixture.Commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(doc.Id, 1, "body", "Left", "", "guidance", [], [], KnowledgeLifecycle.Stable, fixture.Caller));
        Assert.True(update.IsSuccess, update.Error?.ToString());
        var left = fixture.Export().Single(f => KnowledgeEventCodec.Decode(f).Document.Revision == 2);
        var fork = KnowledgeEventCodec.Decode(left);
        var right = KnowledgeEventCodec.Encode(fork with { Document = fork.Document with { Title = "Right" } });
        File.WriteAllBytes(fixture.EventPath(right.Id), right.Bytes);
        fixture.Git("add", "knowledge-events");
        fixture.Git("-c", "user.name=Tester", "-c", "user.email=test@example.com", "commit", "-qm", "Fork");
        var registry = fixture.Registry;
        var id = fixture.Workspace.Id;
        Assert.Equal(doc.Id, Assert.Single(KnowledgeWorkspaceBootstrap.Initialize(registry, id).Conflicts));
        var blocked = await fixture.Commands.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(doc.Id, 1, "concept:blocked", fixture.Caller));
        Assert.True(blocked.IsFailure);
        var resolution = new KnowledgeEvent(fork.Document with { Revision = 3, Title = "Resolved" }, [left.Id, right.Id]);
        Assert.Throws<InvalidOperationException>(() =>
            KnowledgeWorkspaceOutbox.Resolve(registry, id, resolution with { Parents = [left.Id] }));
        Assert.Throws<InvalidDataException>(() =>
            KnowledgeWorkspaceOutbox.Resolve(registry, id, resolution with { Document = resolution.Document with { Revision = 7 } }));
        Assert.Equal(2L, fixture.Sql("SELECT count(*) FROM knowledge_outbox"));
        Assert.Empty(KnowledgeWorkspaceOutbox.Resolve(registry, id, resolution).Conflicts);
        Assert.Empty(KnowledgeWorkspaceOutbox.Resolve(registry, id, resolution).Conflicts);
        Assert.Equal("Resolved", fixture.Sql("SELECT title FROM knowledge_documents"));
        Assert.Equal(KnowledgeEventCodec.Encode(resolution).Id, fixture.Sql("SELECT event_id FROM knowledge_event_heads"));
        Assert.Equal(3L, fixture.Sql("SELECT count(*) FROM knowledge_outbox"));
    }

    private sealed class WorkspaceFixture : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory().FullName;
        private readonly ServiceProvider _provider;
        private readonly IServiceScope _scope;
        public KnowledgeWorkspaceRegistry Registry { get; }
        public KnowledgeWorkspace Workspace { get; }
        public IServiceProvider Services => _scope.ServiceProvider;
        public ICommandBus Commands => Services.GetRequiredService<ICommandBus>();
        public MutationContext Caller => CallerContext(AttributionKind.Agent, "test", DateTimeOffset.UtcNow);

        public WorkspaceFixture()
        {
            Git("init", "-qb", "main");
            Registry = new KnowledgeWorkspaceRegistry(_root);
            Workspace = Registry.Register(_root);
            KnowledgeWorkspaceBootstrap.Initialize(Registry, Workspace.Id);
            _provider = CreateProvider(Path.Combine(_root, "shared.sqlite"), workspace: Workspace);
            _scope = _provider.CreateScope();
        }

        public async Task<KnowledgeDocumentWriteResponse> Create(string name, KnowledgeConceptRelationship[]? links = null)
        {
            var result = await Commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new("concept:" + name, "body", name, "", "guidance", [], [], KnowledgeLifecycle.Stable, Caller, links));
            Assert.True(result.IsSuccess, result.Error?.ToString());
            return result.Value!;
        }

        public KnowledgeEventFile[] Export() => KnowledgeWorkspaceOutbox.Export(Registry, Workspace.Id)
            .Select(id => new KnowledgeEventFile(id, File.ReadAllBytes(EventPath(id)))).ToArray();
        public string EventPath(string id) => Path.Combine(_root, KnowledgeGitEvents.DirectoryName, id);

        public void Git(params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = _root, UseShellExecute = false };
            foreach (var argument in args) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }

        public object? Sql(string sql)
        {
            using var db = new SqliteConnection($"Data Source={Workspace.DatabasePath};Pooling=False");
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }

        public void Dispose()
        {
            _scope.Dispose();
            _provider.Dispose();
            Directory.Delete(_root, true);
        }
    }
}
