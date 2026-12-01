using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Cli;
using Cylon.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Cylon.Infrastructure.Knowledge;
using Microsoft.Data.Sqlite;

namespace Cylon.Tests.Cli;

public sealed partial class InitCommandTests
{
    [Fact]
    public async Task MigrationPreservesCurrentGraphAndLocalReviewsAndRebuildsIndexes()
    {
        var folder = CreateTestDirectory();
        var root = Path.Combine(folder, "main");
        var clone = Path.Combine(folder, "clone");
        try
        {
            CreateRepository(root);
            Directory.CreateDirectory(Path.Combine(root, "src"));
            File.WriteAllText(Path.Combine(root, "src", "Example.cs"), "SearchableGitSource");
            if (!OperatingSystem.IsWindows())
            {
                var external = Path.Combine(folder, "private.txt");
                File.WriteAllText(external, "OutsideSourceSentinel");
                File.CreateSymbolicLink(Path.Combine(root, "src", "Missing.cs"), external);
            }
            RunGit(root, "add", "--", "src");
            RunGit(root, "commit", "-qm", "Add local source");
            InitializeDatabase(root); // Create a legacy installation before upgrading.
            RepositoryInitializer.Initialize(root);
            var registry = new KnowledgeWorkspaceRegistry(root);
            var main = registry.Main!;
            var shared = Path.Combine(root, ".cylon", "work-items.sqlite");
            var doc = PopulateLegacy(shared);
            using var error = new StringWriter();
            Assert.True(Program.Execute(["knowledge", "migrate"], root, TextWriter.Null, error) == 0, error.ToString());
            var first = KnowledgeBaselineMigration.Verify(registry, main.Id, shared);
            Assert.Equal(2, first.Documents);
            Assert.Equal(1, first.Relationships);
            Assert.Equal(1, first.Reviews);
            Assert.Equal(first, KnowledgeBaselineMigration.Run(registry, main.Id, shared));
            Assert.Equal(0, Program.Execute(["knowledge", "verify"], root, TextWriter.Null, error));
            Assert.Equal(3L, MigrationScalar(first.BackupPath, "SELECT count(*) FROM knowledge_revisions"));
            Assert.Equal(2L, Scalar(main, "SELECT count(*) FROM knowledge_revisions WHERE reference LIKE 'concept:%'"));
            Assert.Equal(1L, Scalar(main, "SELECT change_sequence FROM knowledge_reviews WHERE summary='main only'"));
            Assert.Equal(2L, Scalar(main, "SELECT count(*) FROM knowledge_indexing_jobs WHERE state='pending'"));
            Assert.Equal(0L, Scalar(main, "SELECT count(*) FROM knowledge_embeddings"));
            Assert.Equal(2L, Scalar(main, "SELECT count(*) FROM knowledge_documents_fts WHERE knowledge_documents_fts MATCH 'Body'"));
            await AssertSourceSearch(main, shared);
            Assert.Equal(2, KnowledgeWorkspaceOutbox.Export(registry, main.Id).Count);
            var exported = KnowledgeWorkspaceOutbox.Export(registry, main.Id);
            foreach (var id in exported)
            {
                var payload = File.ReadAllBytes(Path.Combine(root, KnowledgeGitEvents.DirectoryName, id));
                Assert.DoesNotContain("SearchableGitSource", System.Text.Encoding.UTF8.GetString(payload));
            }
            Assert.Throws<InvalidOperationException>(() => KnowledgeBaselineMigration.Cutover(registry, main.Id, shared));
            Assert.Equal(3L, MigrationScalar(shared, "SELECT count(*) FROM knowledge_revisions"));
            RunGit(root, "add", "--", KnowledgeGitEvents.DirectoryName);
            RunGit(root, "commit", "--quiet", "-m", "Baseline");
            RunGit(folder, "clone", "--quiet", root, clone);
            RunGit(clone, "config", "user.email", "cli-tests@example.invalid");
            RunGit(clone, "config", "user.name", "CLI Tests");
            RepositoryInitializer.Initialize(clone);
            var rebuilt = new KnowledgeWorkspaceRegistry(clone).Main!;
            await AssertSourceSearch(rebuilt, Path.Combine(clone, ".cylon", "work-items.sqlite"));
            Assert.Equal(doc.Id.ToString("D"), Scalar(rebuilt, "SELECT document_id FROM knowledge_aliases WHERE old_reference='concept:old'"));
            Assert.Equal("citation", Scalar(rebuilt, "SELECT citation_id FROM knowledge_document_sources WHERE resource='src/Example.cs'"));
            Assert.Equal("evidence", Scalar(rebuilt, "SELECT context FROM knowledge_edges"));
            Assert.Equal(0L, Scalar(rebuilt, "SELECT count(*) FROM knowledge_reviews"));
            Assert.Equal(2L, Scalar(rebuilt, "SELECT count(*) FROM knowledge_revisions WHERE reference LIKE 'concept:%'"));

            // An existing installation can pull the seed commit before migrating its own legacy knowledge.
            var cloneShared = Path.Combine(clone, ".cylon", "work-items.sqlite");
            using (var source = new SqliteConnection($"Data Source={first.BackupPath};Pooling=False"))
            using (var target = new SqliteConnection($"Data Source={cloneShared};Pooling=False"))
            {
                source.Open();
                target.Open();
                source.BackupDatabase(target);
            }
            var cloneRegistry = new KnowledgeWorkspaceRegistry(clone);
            var baseline = KnowledgeGitEvents.ReadCommitted(clone)
                .Select(file => (file, state: KnowledgeEventCodec.Decode(file).Document)).Single(x => x.state.Id == doc.Id);
            CommitEvent(clone, baseline.state with { Title = "Committed revision", Revision = baseline.state.Revision + 1 }, baseline.file.Id);
            RepositoryInitializer.Initialize(clone);
            var restored = KnowledgeBaselineMigration.Run(cloneRegistry, rebuilt.Id, cloneShared);
            Assert.Equal(first.Fingerprint, restored.Fingerprint);
            Assert.Equal(restored, KnowledgeBaselineMigration.Run(cloneRegistry, rebuilt.Id, cloneShared));
            Assert.Equal(1L, Scalar(rebuilt, "SELECT change_sequence FROM knowledge_reviews"));
            Assert.Equal(0L, Scalar(rebuilt, "SELECT count(*) FROM knowledge_outbox"));
            File.WriteAllText(Path.Combine(clone, "src", "Example.cs"), "ChangedGitSource");
            RunGit(clone, "add", "--", "src/Example.cs");
            RunGit(clone, "commit", "-qm", "Change local source");
            KnowledgeWorkspaceOutbox.Acknowledge(cloneRegistry, rebuilt.Id);
            KnowledgeBaselineMigration.Verify(cloneRegistry, rebuilt.Id, cloneShared);
            Scalar(rebuilt, "DELETE FROM knowledge_documents_fts WHERE reference='source:src/Example.cs'");
            Assert.Throws<InvalidDataException>(() => KnowledgeBaselineMigration.Verify(cloneRegistry, rebuilt.Id, cloneShared));
            RepositoryInitializer.Initialize(clone);
            KnowledgeBaselineMigration.Verify(cloneRegistry, rebuilt.Id, cloneShared);
            Assert.Equal(1L, Scalar(rebuilt, "SELECT count(*) FROM knowledge_documents_fts WHERE knowledge_documents_fts MATCH 'ChangedGitSource'"));
            Assert.Equal(0, Program.Execute(["knowledge", "cutover"], clone, TextWriter.Null, error));
            Assert.Equal(0, Program.Execute(["knowledge", "cutover"], clone, TextWriter.Null, error));
            RepositoryInitializer.Initialize(clone);
            Assert.Equal(0L, MigrationScalar(cloneShared, "SELECT count(*) FROM sqlite_schema WHERE name GLOB 'knowledge_*'"));
            Assert.Equal(1L, MigrationScalar(cloneShared, "SELECT count(*) FROM sqlite_schema WHERE name='plans'"));
            Assert.Equal(1L, MigrationScalar(restored.BackupPath, "SELECT count(*) FROM knowledge_reviews"));
            Assert.Equal("Committed revision", Scalar(rebuilt, "SELECT title FROM knowledge_documents WHERE reference='concept:seed'"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void MigrationRollsBackFailedProjectionAndDetectsSubsequentDrift()
    {
        var root = CreateTestDirectory();
        try
        {
            CreateRepository(root);
            InitializeDatabase(root); // Create a legacy installation before upgrading.
            RepositoryInitializer.Initialize(root);
            var registry = new KnowledgeWorkspaceRegistry(root);
            var main = registry.Main!;
            var shared = Path.Combine(root, ".cylon", "work-items.sqlite");
            PopulateLegacy(shared);
            Scalar(main, "CREATE TRIGGER fail BEFORE INSERT ON knowledge_outbox BEGIN SELECT RAISE(ABORT,'test fault'); END");
            Assert.Throws<SqliteException>(() => KnowledgeBaselineMigration.Run(registry, main.Id, shared));
            Assert.Equal(0L, Scalar(main, "SELECT count(*) FROM knowledge_documents"));
            Assert.Equal(0L, Scalar(main, "SELECT count(*) FROM knowledge_changes"));
            Assert.Equal(3L, MigrationScalar(shared, "SELECT count(*) FROM knowledge_revisions"));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(shared)!, "knowledge-recovery-*.sqlite"));
            Scalar(main, "DROP TRIGGER fail");
            var verified = KnowledgeBaselineMigration.Run(registry, main.Id, shared);
            MigrationScalar(shared, "UPDATE knowledge_documents SET title='Legacy writer' WHERE reference='concept:seed'");
            Assert.Throws<InvalidDataException>(() => KnowledgeBaselineMigration.Verify(registry, main.Id, shared));
            Assert.Throws<InvalidDataException>(() => KnowledgeBaselineMigration.Run(registry, main.Id, shared));
            Assert.Equal("Seed", Scalar(main, "SELECT title FROM knowledge_documents WHERE reference='concept:seed'"));
            Assert.Equal("Seed", MigrationScalar(verified.BackupPath, "SELECT title FROM knowledge_documents WHERE reference='concept:seed'"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void MigrationBackupIncludesCommittedWalAndPreservesExistingDestination()
    {
        var folder = CreateTestDirectory();
        var root = Path.Combine(folder, "main");
        try
        {
            CreateRepository(root);
            var shared = InitializeDatabase(root);
            using var writer = new SqliteConnection($"Data Source={shared};Pooling=False");
            writer.Open();
            using var command = writer.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL;CREATE TABLE backup_probe(value TEXT);INSERT INTO backup_probe VALUES ('first')";
            command.ExecuteNonQuery();
            var backup = Path.Combine(folder, "isolated.sqlite");
            using var error = new StringWriter();
            Assert.True(Program.Execute(["knowledge", "backup", backup], root, TextWriter.Null, error) == 0, error.ToString());
            command.CommandText = "UPDATE backup_probe SET value='second'";
            command.ExecuteNonQuery();
            Assert.Equal(1, Program.Execute(["knowledge", "backup", backup], root, TextWriter.Null, error));
            Assert.Equal("first", MigrationScalar(backup, "SELECT value FROM backup_probe"));
            Assert.False(File.Exists(Path.Combine(root, ".cylon", "knowledge.sqlite")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void MigrationOfEmptyLegacyCorpusIsRepeatable()
    {
        var root = CreateTestDirectory();
        try
        {
            CreateRepository(root);
            InitializeDatabase(root); // Create a legacy installation before upgrading.
            RepositoryInitializer.Initialize(root);
            var registry = new KnowledgeWorkspaceRegistry(root);
            var main = registry.Main!;
            var shared = Path.Combine(root, ".cylon", "work-items.sqlite");
            var first = KnowledgeBaselineMigration.Run(registry, main.Id, shared);
            Assert.Equal(0, first.Documents);
            Assert.Equal(first, KnowledgeBaselineMigration.Run(registry, main.Id, shared));
            Assert.Equal(first, KnowledgeBaselineMigration.Verify(registry, main.Id, shared));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task AssertSourceSearch(KnowledgeWorkspace workspace, string shared)
    {
        using var provider = new ServiceCollection().AddSqlitePersistence(shared, _ => workspace).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IKnowledgeReader>();
        var hit = await reader.SearchAsync(new SearchKnowledgeQuery("SearchableGitSource"));
        Assert.Equal("source:src/Example.cs", Assert.Single(hit.Value!.Results).Reference);
        Assert.Contains("unavailable_sources:1", hit.Value.Diagnostics.Warnings);
        var outside = await reader.SearchAsync(new SearchKnowledgeQuery("OutsideSourceSentinel"));
        Assert.Empty(outside.Value!.Results);
        var missing = await reader.SearchAsync(new SearchKnowledgeQuery("src/Missing.cs", KnowledgeSearchMode.Literal, "source:"));
        Assert.Contains("source:missing", Assert.Single(missing.Value!.Results).Warnings);
    }

    private static WorkspaceDocumentState PopulateLegacy(string path)
    {
        var doc = Seed();
        var other = Guid.NewGuid();
        MigrationScalar(path, $"""
            INSERT INTO knowledge_documents VALUES
              ('{doc.Id}','concept:seed','Concept','Body','Seed','Description','Stable',3,'{EventTime}','{EventTime}','{doc.ContentHash}','concept','ready'),
              ('{other}','concept:target','Concept','Body','Target','','Draft',1,'{EventTime}',NULL,'{doc.ContentHash}','concept','ready');
            INSERT INTO knowledge_revisions SELECT id,revision,reference,markdown,title,description,NULL,lifecycle,content_hash,'legacy',created_at,'created'
              FROM knowledge_documents;
            INSERT INTO knowledge_revisions SELECT id,1,'concept:old','Earlier','Earlier','',NULL,lifecycle,content_hash,'legacy',created_at,'created'
              FROM knowledge_documents WHERE reference='concept:seed';
            INSERT INTO knowledge_types VALUES('{doc.Id}','architecture'),('{other}','guide');
            INSERT INTO knowledge_tags VALUES('guide');
            INSERT INTO knowledge_document_tags VALUES('{doc.Id}','guide',0);
            INSERT INTO knowledge_sources VALUES('src/Example.cs'),('src/Missing.cs');
            INSERT INTO knowledge_document_sources VALUES('{doc.Id}','src/Example.cs','citation','Source title',0),('{doc.Id}','src/Missing.cs',NULL,NULL,1);
            INSERT INTO knowledge_aliases VALUES('concept:old','{doc.Id}','{EventTime}');
            INSERT INTO knowledge_edges VALUES('{Guid.NewGuid()}','concept:seed','concept:target','supports','AuthoredAssertion',
              'concept:seed',2,'line 4','evidence','anchor','target',1,'{EventTime}');
            INSERT INTO knowledge_changes VALUES(1,'reviewed','concept:old',1,'review','{EventTime}');
            INSERT INTO knowledge_reviews VALUES(1,'{Guid.NewGuid()}','{doc.Id}',1,'{EventTime}','accurate','main only','[]','agent','reviewer');
            """);
        return doc;
    }

    private static object? MigrationScalar(string path, string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
