using System.Diagnostics;
using System.Text;
using Cylon.Cli;
using Cylon.Application.Auditing;
using Cylon.Application.Contracts.WorkActors;
using Cylon.Application.WorkActors;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;

namespace Cylon.Tests.Cli;

public sealed partial class InitCommandTests
{
    [Fact]
    public void ProjectLink_RequiresGitBeforeContactingHost()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-no-git-").FullName;
        try
        {
            using var error = new StringWriter();
            Assert.Equal(1, Program.Execute(["project", "link", Guid.NewGuid().ToString()], directory, TextWriter.Null, error));
            Assert.Contains("not inside a Git working tree", error.ToString());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void ProjectCheckout_ReportsSameGitCommonDirectoryForLinkedWorktrees()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        var worktree = Path.Combine(testDirectory, "worktree");
        CreateRepository(repository);
        try
        {
            RunGit(repository, "worktree", "add", "-b", "other", worktree);
            using var first = new StringWriter();
            using var second = new StringWriter();
            Assert.Equal(0, Program.Execute(["project", "checkout"], repository, first, TextWriter.Null));
            Assert.Equal(0, Program.Execute(["project", "checkout"], worktree, second, TextWriter.Null));
            Assert.Equal(first.ToString(), second.ToString());
            Assert.Equal(Path.Combine(repository, ".git"), first.ToString().Trim());
        }
        finally { Directory.Delete(testDirectory, recursive: true); }
    }

    [Fact]
    public async Task Init_WithRepeatedCalls_DoesNotProvisionActorsOrAuditEntries()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var databasePath = InitializeDatabase(repository);

            var results = await Task.WhenAll(
                Task.Run(() => RunCli(repository)),
                Task.Run(() => RunCli(repository)));

            Assert.All(results, result => Assert.True(result.ExitCode == 0, result.Error));
            Assert.All(results, result => Assert.DoesNotContain("Default Human actor ID", result.Output));
            Assert.Contains("No changes", RunCli(repository).Output);
            Assert.True(File.Exists(Path.Combine(repository, ".agents", "cylon-install.json")));
            Assert.Single(File.ReadAllLines(Path.Combine(repository, "AGENTS.md")), line => line == "<!-- cylon:begin -->");
            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            connection.Open();
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM work_actors";
            Assert.Equal(0L, query.ExecuteScalar());
            query.CommandText = "SELECT COUNT(*) FROM audit_entries";
            Assert.Equal(0L, query.ExecuteScalar());
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Init_WithExistingHuman_PreservesActorAndAuditHistory()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var databasePath = InitializeDatabase(repository);
            var existingId = Guid.NewGuid();
            await CreateHuman(databasePath, existingId);
            string existingPayload;
            string existingAuditPayload;
            using (var snapshotConnection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                snapshotConnection.Open();
                using var snapshotQuery = snapshotConnection.CreateCommand();
                snapshotQuery.CommandText = "SELECT payload FROM work_actors WHERE id = $id";
                snapshotQuery.Parameters.AddWithValue("$id", existingId.ToString());
                existingPayload = Assert.IsType<string>(snapshotQuery.ExecuteScalar());
                snapshotQuery.Parameters.Clear();
                snapshotQuery.CommandText = "SELECT payload FROM audit_entries";
                existingAuditPayload = Assert.IsType<string>(snapshotQuery.ExecuteScalar());
            }

            var result = RunCli(repository);

            Assert.True(result.ExitCode == 0, result.Error);
            Assert.DoesNotContain("Default Human actor ID", result.Output);
            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            connection.Open();
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM work_actors";
            Assert.Equal(1L, query.ExecuteScalar());
            query.CommandText = "SELECT payload FROM work_actors WHERE id = $id";
            query.Parameters.AddWithValue("$id", existingId.ToString());
            Assert.Equal(existingPayload, query.ExecuteScalar());
            query.Parameters.Clear();
            query.CommandText = "SELECT COUNT(*) FROM audit_entries";
            Assert.Equal(1L, query.ExecuteScalar());
            query.CommandText = "SELECT payload FROM audit_entries";
            Assert.Equal(existingAuditPayload, query.ExecuteScalar());
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Init_WithExistingInactiveHuman_PreservesActorAndAuditHistory()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var databasePath = InitializeDatabase(repository);
            var existingId = Guid.NewGuid();
            await CreateHuman(databasePath, existingId, deactivate: true);

            var result = RunCli(repository);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("Default Human actor ID", result.Output);
            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            connection.Open();
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM work_actors";
            Assert.Equal(1L, query.ExecuteScalar());
            query.CommandText = "SELECT payload FROM work_actors WHERE id = $id";
            query.Parameters.AddWithValue("$id", existingId.ToString());
            using var actor = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(query.ExecuteScalar()));
            Assert.False(actor.RootElement.GetProperty("IsActive").GetBoolean());
            query.Parameters.Clear();
            query.CommandText = "SELECT COUNT(*) FROM audit_entries";
            Assert.Equal(1L, query.ExecuteScalar());
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_RepeatedFromMainAndWorktree_DoesNotProvisionActorsOrAuditEntries()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        var worktree = Path.Combine(testDirectory, "linked");
        CreateRepository(repository);
        try
        {
            RunGit(repository, "worktree", "add", "--quiet", "-b", "linked", worktree);
            var first = RunCli(repository);
            var second = RunCli(worktree);
            var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");
            using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            connection.Open();
            using var query = connection.CreateCommand();

            Assert.True(first.ExitCode == 0, first.Error);
            Assert.True(second.ExitCode == 0, second.Error);
            var registry = new Cylon.Infrastructure.Knowledge.KnowledgeWorkspaceRegistry(repository);
            var main = registry.Main!;
            var linked = registry.Register(worktree);
            Assert.Equal(2, registry.RegisteredIds().Count());
            Assert.NotEqual(main.Id, linked.Id);
            Assert.Equal(Path.Combine(worktree, ".cylon", "knowledge.sqlite"), linked.DatabasePath);
            Assert.NotEqual(main.DatabasePath, linked.DatabasePath);
            Assert.Equal(linked, registry.Resolve(linked.Id));
            var alternatePath = Path.Combine(worktree, ".") + Path.DirectorySeparatorChar;
            if (OperatingSystem.IsWindows())
                alternatePath = alternatePath.ToUpperInvariant().Replace(Path.DirectorySeparatorChar, '/');
            Assert.Equal(linked, registry.Find(alternatePath));
            using var workspaceOutput = new StringWriter();
            Assert.Equal(0, Program.Execute(["workspace"], worktree, workspaceOutput, TextWriter.Null));
            Assert.Equal(linked.Id, Guid.Parse(workspaceOutput.ToString()));
            Assert.DoesNotContain("Default Human actor ID", first.Output);
            Assert.DoesNotContain("Default Human actor ID", second.Output);
            query.CommandText = "SELECT COUNT(*) FROM work_actors";
            Assert.Equal(0L, query.ExecuteScalar());
            query.CommandText = "SELECT COUNT(*) FROM audit_entries";
            Assert.Equal(0L, query.ExecuteScalar());
            Assert.False(File.Exists(Path.Combine(repository, ".cylon", "config.json")));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_OutsideGitWorkingTree_ReturnsClearError()
    {
        var repositoryRoot = RunGit(AppContext.BaseDirectory, "rev-parse", "--show-toplevel")
            .TrimEnd('\r', '\n');
        var parentDirectory = Directory.GetParent(repositoryRoot)!.FullName;

        var result = RunCli(parentDirectory);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Git working tree", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Init_FromRepositoryRootAndNestedDirectory_CreatesIgnoredDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var originalIgnoreFile = File.ReadAllText(Path.Combine(repository, ".gitignore"));
            var nestedDirectory = Path.Combine(repository, "nested", "directory");
            Directory.CreateDirectory(nestedDirectory);

            var rootResult = RunCli(repository);
            var nestedResult = RunCli(nestedDirectory);
            var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");

            Assert.Equal(0, rootResult.ExitCode);
            Assert.Equal(0, nestedResult.ExitCode);
            Assert.True(File.Exists(databasePath));
            Assert.Contains(databasePath, rootResult.Output);
            Assert.Equal(string.Empty, nestedResult.Error);
            Assert.Equal(originalIgnoreFile, File.ReadAllText(Path.Combine(repository, ".gitignore")));
            Assert.Equal(string.Empty, RunGit(repository, "status", "--porcelain", "--", ".gitignore"));
            AssertIgnored(repository,
                ".cylon/work-items.sqlite",
                ".cylon/work-items.sqlite-wal",
                ".cylon/work-items.sqlite-shm",
                ".cylon/work-items.sqlite-journal");
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_FromNestedDirectory_InstallsPortableSkillsAndPreservesLocalEdits()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var workingDirectory = Directory.CreateDirectory(Path.Combine(repository, "nested")).FullName;
            var skillsDirectory = Path.Combine(repository, ".agents", "skills", "cylon");

            var standards = Path.Combine(repository, "CODING_STANDARDS.md");
            var glossary = Path.Combine(repository, "GLOSSARY.md");
            var first = RunCli(workingDirectory);

            Assert.True(first.ExitCode == 0, first.Error);
            Assert.Contains(skillsDirectory, first.Output);
            Assert.Contains("# Coding standards", File.ReadAllText(standards));
            var glossaryTemplate = File.ReadAllText(glossary);
            Assert.Contains("## Language", glossaryTemplate);
            Assert.Contains("**Workspace**:", glossaryTemplate);
            Assert.Contains("_Avoid_:", glossaryTemplate);
            Assert.False(Directory.Exists(Path.Combine(repository, "specs")));
            Assert.False(Directory.Exists(Path.Combine(workingDirectory, ".agents")));
            Assert.False(Directory.Exists(Path.Combine(repository, ".agents", "skills", "engineering")));
            Assert.False(Directory.Exists(Path.Combine(repository, ".agents", "skills", "productivity")));
            foreach (var name in new[] { "cylon-knowledge", "cylon-planning", "cylon-work-management", "using-cylon" })
            {
                var contents = File.ReadAllText(Path.Combine(skillsDirectory, name, "SKILL.md"));
                Assert.Contains($"name: {name}", contents);
            }

            var knowledgeDirectory = Path.Combine(repository, ".agents", "skills", "knowledge");
            foreach (var name in new[] { "retrieve-knowledge", "write-knowledge", "knowledge-review" })
            {
                var contents = File.ReadAllText(Path.Combine(knowledgeDirectory, name, "SKILL.md"));
                Assert.Contains($"name: {name}", contents);
                Assert.Contains($".agents/skills/knowledge/{name}/SKILL.md", File.ReadAllText(Path.Combine(repository, "AGENTS.md")));
            }
            Assert.False(Directory.Exists(Path.Combine(skillsDirectory, "knowledge-review")));

            var skill = Path.Combine(skillsDirectory, "using-cylon", "SKILL.md");
            var reference = Path.Combine(skillsDirectory, "using-cylon", "references", "http.md");
            var originalReference = File.ReadAllBytes(reference);
            File.WriteAllText(skill, "Local edit");
            File.WriteAllText(standards, "Local standards\r\n");
            File.WriteAllText(glossary, "Local glossary\r\n");
            File.Delete(reference);

            var second = RunCli(workingDirectory);

            Assert.True(second.ExitCode == 0, second.Error);
            Assert.Equal("Local edit", File.ReadAllText(skill));
            Assert.Equal("Local standards\r\n", File.ReadAllText(standards));
            Assert.Equal("Local glossary\r\n", File.ReadAllText(glossary));
            Assert.Equal(originalReference, File.ReadAllBytes(reference));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WithExtraSkills_InstallsBothGroupsAndPreservesLocalEdits()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var workingDirectory = Directory.CreateDirectory(Path.Combine(repository, "nested")).FullName;
            var skillsDirectory = Path.Combine(repository, ".agents", "skills");
            var engineering = Path.Combine(skillsDirectory, "engineering");
            var productivity = Path.Combine(skillsDirectory, "productivity");

            var glossaryMap = Path.Combine(repository, "GLOSSARY-MAP.md");
            File.WriteAllText(glossaryMap, "# Glossary Map\n");

            var first = RunCli(workingDirectory, "--with-extra-skills");

            Assert.True(first.ExitCode == 0, first.Error);
            Assert.Contains(engineering, first.Output);
            Assert.False(File.Exists(Path.Combine(repository, "GLOSSARY.md")));
            Assert.Equal("# Glossary Map\n", File.ReadAllText(glossaryMap));
            Assert.Contains(productivity, first.Output);
            Assert.False(Directory.Exists(Path.Combine(workingDirectory, ".agents")));
            Assert.True(File.Exists(Path.Combine(skillsDirectory, "cylon", "using-cylon", "SKILL.md")));
            Assert.True(File.Exists(Path.Combine(engineering, "prototype", "LICENSE")));
            Assert.True(File.Exists(Path.Combine(engineering, "prototype", "UI.md")));
            foreach (var name in new[] { "what-next", "implement", "implement-plan", "to-plan", "to-work-items" })
            {
                var command = Path.Combine(engineering, name);
                Assert.Contains($"name: {name}", File.ReadAllText(Path.Combine(command, "SKILL.md")));
                Assert.Contains("allow_implicit_invocation: false",
                    File.ReadAllText(Path.Combine(command, "agents", "openai.yaml")));
            }
            var skill = Path.Combine(engineering, "prototype", "SKILL.md");
            var metadata = Path.Combine(productivity, "writing-for-agents", "agents", "openai.yaml");
            Assert.True(File.Exists(Path.Combine(productivity, "writing-for-agents", "SKILL.md")));
            var originalMetadata = File.ReadAllBytes(metadata);
            File.WriteAllText(skill, "Local edit");
            File.Delete(metadata);

            var second = RunCli(workingDirectory);

            Assert.True(second.ExitCode == 0, second.Error);
            Assert.Equal("Local edit", File.ReadAllText(skill));
            Assert.Equal(originalMetadata, File.ReadAllBytes(metadata));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WithLinkedSkillDirectory_ReportsFailureWithoutWritingThroughLink()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var externalDirectory = Directory.CreateDirectory(Path.Combine(testDirectory, "external")).FullName;
            Directory.CreateSymbolicLink(Path.Combine(repository, ".agents"), externalDirectory);

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("is a link", result.Error);
            Assert.Empty(Directory.EnumerateFileSystemEntries(externalDirectory));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_FromLinkedWorktree_UsesMainCheckoutDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        var linkedWorktree = Path.Combine(testDirectory, "linked");
        CreateRepository(repository);
        try
        {
            RunGit(repository, "worktree", "add", "--quiet", linkedWorktree, "--detach");

            var result = RunCli(linkedWorktree);

            Assert.Equal(0, result.ExitCode);
            Assert.True(File.Exists(Path.Combine(repository, ".cylon", "work-items.sqlite")));
            Assert.False(Directory.Exists(Path.Combine(linkedWorktree, ".cylon")));
            Assert.True(File.Exists(Path.Combine(linkedWorktree, ".agents", "skills", "cylon", "using-cylon", "SKILL.md")));
            Assert.False(Directory.Exists(Path.Combine(repository, ".agents")));
            Assert.Contains(Path.Combine(repository, ".cylon", "work-items.sqlite"), result.Output);
            Assert.Equal(0, RunCli(repository, "--with-extra-skills").ExitCode);
            Assert.False(Directory.Exists(Path.Combine(linkedWorktree, ".agents", "skills", "engineering")));
            Assert.True(Directory.Exists(Path.Combine(repository, ".agents", "skills", "engineering")));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_InSeparateRepositories_CreatesSeparateDatabases()
    {
        var testDirectory = CreateTestDirectory();
        var firstRepository = Path.Combine(testDirectory, "first");
        var secondRepository = Path.Combine(testDirectory, "second");
        CreateRepository(firstRepository);
        CreateRepository(secondRepository);
        try
        {
            var firstResult = RunCli(firstRepository);
            var secondResult = RunCli(secondRepository);

            Assert.Equal(0, firstResult.ExitCode);
            Assert.Equal(0, secondResult.ExitCode);
            Assert.NotEqual(
                Path.Combine(firstRepository, ".cylon", "work-items.sqlite"),
                Path.Combine(secondRepository, ".cylon", "work-items.sqlite"));
            Assert.True(File.Exists(Path.Combine(firstRepository, ".cylon", "work-items.sqlite")));
            Assert.True(File.Exists(Path.Combine(secondRepository, ".cylon", "work-items.sqlite")));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_RepeatedCalls_PreserveDatabaseDataAndExistingExcludes()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var excludePath = GetGitPath(repository, "info/exclude");
            File.AppendAllText(excludePath, "# local rule\n*.scratch\n");
            var firstResult = RunCli(repository);
            var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");

            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE test_marker (value TEXT NOT NULL); INSERT INTO test_marker VALUES ('preserved');";
                command.ExecuteNonQuery();
            }

            var secondResult = RunCli(repository);
            var excludes = File.ReadAllText(excludePath);
            using var verify = new SqliteConnection($"Data Source={databasePath};Pooling=False");
            verify.Open();
            using var query = verify.CreateCommand();
            query.CommandText = "SELECT value FROM test_marker";

            Assert.Equal(0, firstResult.ExitCode);
            Assert.Equal(0, secondResult.ExitCode);
            Assert.Equal("preserved", query.ExecuteScalar());
            Assert.Contains("# local rule\n*.scratch\n", excludes);
            Assert.Equal(1, excludes.Split("/.cylon/", StringSplitOptions.None).Length - 1);
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WithInvalidDatabase_DoesNotReplaceItsContents()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");
            Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
            var original = Encoding.UTF8.GetBytes("not an SQLite database");
            File.WriteAllBytes(databasePath, original);

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("database", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(original, File.ReadAllBytes(databasePath));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WithUnsupportedSchema_DoesNotChangeDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");
            Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version = 999";
                command.ExecuteNonQuery();
            }
            var original = File.ReadAllBytes(databasePath);

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("schema", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(original, File.ReadAllBytes(databasePath));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WithInvalidSchema_DoesNotChangeDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");
            Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
            using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version = 3";
                command.ExecuteNonQuery();
            }
            var original = File.ReadAllBytes(databasePath);

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("schema", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(original, File.ReadAllBytes(databasePath));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WithTrackedCylonPath_ReportsConflictBeforeWriting()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var trackedPath = Path.Combine(repository, ".cylon", "tracked.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(trackedPath)!);
            File.WriteAllText(trackedPath, "tracked");
            RunGit(repository, "add", ".cylon/tracked.txt");
            RunGit(repository, "commit", "--quiet", "-m", "track cylon path");
            var excludePath = GetGitPath(repository, "info/exclude");
            var originalExcludes = File.ReadAllText(excludePath);

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains(".cylon/tracked.txt", result.Error);
            Assert.False(File.Exists(Path.Combine(repository, ".cylon", "work-items.sqlite")));
            Assert.Equal(originalExcludes, File.ReadAllText(excludePath));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WhenGitExcludePathIsNotAFile_ReportsGitExcludeFailure()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var excludePath = GetGitPath(repository, "info/exclude");
            File.Delete(excludePath);
            Directory.CreateDirectory(excludePath);

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("exclude", result.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WhenGitCannotReadRepositoryConfiguration_ReportsGitFailure()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var excludePath = GetGitPath(repository, "info/exclude");
            var originalExcludes = File.ReadAllText(excludePath);
            File.AppendAllText(Path.Combine(repository, ".git", "config"), "\n[invalid\n");

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Git command", result.Error);
            Assert.False(File.Exists(Path.Combine(repository, ".cylon", "work-items.sqlite")));
            Assert.Equal(originalExcludes, File.ReadAllText(excludePath));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WhenGitExcludeFileIsReadOnly_ReportsPermissionFailure()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        var excludePath = GetGitPath(repository, "info/exclude");
        var originalExcludes = File.ReadAllText(excludePath);
        var originalAttributes = File.GetAttributes(excludePath);
        var originalUnixMode = OperatingSystem.IsWindows()
            ? default
            : File.GetUnixFileMode(excludePath);
        try
        {
            if (OperatingSystem.IsWindows())
                File.SetAttributes(excludePath, originalAttributes | FileAttributes.ReadOnly);
            else
                File.SetUnixFileMode(excludePath, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Could not update the local Git exclude file", result.Error);
            Assert.False(File.Exists(Path.Combine(repository, ".cylon", "work-items.sqlite")));
            Assert.Equal(originalExcludes, File.ReadAllText(excludePath));
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                File.SetAttributes(excludePath, originalAttributes);
            else
                File.SetUnixFileMode(excludePath, originalUnixMode);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Init_WhenDatabasePathIsNotAFile_ReportsDatabaseFailure()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            Directory.CreateDirectory(Path.Combine(repository, ".cylon", "work-items.sqlite"));

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Database initialization failed", result.Error);
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    private static string CreateTestDirectory()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task CreateHuman(string databasePath, Guid id, bool deactivate = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSqlitePersistence(databasePath);
        services.AddScoped<IAfterCommitActions, AfterCommitActions>();
        services.AddApplicationFrameworkServices()
            .AddApplicationFrameworkMiddleware()
            .AddCommandHandlersFromAssembly(typeof(CreateWorkActorHandler).Assembly)
            .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(new CreateWorkActorCommand(
                "Existing Human", null, new(Guid.NewGuid(), DateTimeOffset.UtcNow), id));
        Assert.True(result.IsSuccess, result.Error?.Message);
        if (deactivate)
        {
            var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var store = scope.ServiceProvider.GetRequiredService<
                IStore<Cylon.Domain.WorkActors.WorkActor, Cylon.Domain.WorkActors.WorkActorId>>();
            var deactivated = await work.ExecuteAsync(async cancellationToken =>
            {
                var actor = await store.LoadAsync(new(id), cancellationToken);
                var mutation = Cylon.Domain.WorkActors.WorkActorMutations.Deactivate(
                    actor.Value!, new(new(Guid.NewGuid()), DateTimeOffset.UtcNow));
                Assert.True(mutation.IsSuccess);
                return await store.SaveAsync(actor.Value!, cancellationToken);
            });
            Assert.True(deactivated.IsSuccess, deactivated.Error?.Message);
        }
    }

    private static string InitializeDatabase(string repository)
    {
        var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        SqliteDatabaseInitializer.Initialize(databasePath);
        return databasePath;
    }

    private static void CreateRepository(string path)
    {
        Directory.CreateDirectory(path);
        RunGit(path, "init", "--quiet");
        RunGit(path, "config", "user.email", "cli-tests@example.invalid");
        RunGit(path, "config", "user.name", "CLI Tests");
        File.WriteAllText(Path.Combine(path, ".gitignore"), "bin/\n");
        RunGit(path, "add", ".gitignore");
        RunGit(path, "commit", "--allow-empty", "--quiet", "-m", "initial commit");
    }

    private static (int ExitCode, string Output, string Error) RunCli(string workingDirectory, params string[] options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = Program.Execute(["init", ..options], workingDirectory, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private static string GetGitPath(string repository, string gitPath) =>
        RunGit(repository, "rev-parse", "--path-format=absolute", "--git-path", gitPath)
            .TrimEnd('\r', '\n');

    private static void AssertIgnored(string repository, params string[] paths)
    {
        foreach (var path in paths)
        {
            var result = RunGitResult(repository, ["check-ignore", "--quiet", "--", path]);
            Assert.True(result.ExitCode == 0, result.Error);
        }
    }

    private static string RunGit(string repository, params string[] arguments)
    {
        var result = RunGitResult(repository, arguments);
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output;
    }

    private static (int ExitCode, string Output, string Error) RunGitResult(string repository, string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(repository);
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, outputTask.GetAwaiter().GetResult(), errorTask.GetAwaiter().GetResult());
    }
}
