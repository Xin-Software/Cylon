using System.Diagnostics;
using System.Text;
using Cylon.Cli;
using Microsoft.Data.Sqlite;

namespace Cylon.Tests.Cli;

public sealed class InitCommandTests
{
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
            Assert.Contains(Path.Combine(repository, ".cylon", "work-items.sqlite"), result.Output);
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

    private static (int ExitCode, string Output, string Error) RunCli(string workingDirectory)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = Program.Execute(["init"], workingDirectory, output, error);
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
