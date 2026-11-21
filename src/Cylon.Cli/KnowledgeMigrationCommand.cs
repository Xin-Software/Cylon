using Cylon.Infrastructure.Knowledge;
using Microsoft.Data.Sqlite;

namespace Cylon.Cli;

internal static class KnowledgeMigrationCommand
{
    public static int Run(string directory, string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            var shared = RepositoryInitializer.ResolveDatabasePath(directory);
            if (args is ["knowledge", "backup", var file])
            {
                var backup = Path.GetFullPath(file, directory);
                KnowledgeBaselineMigration.CreateRecoveryBackup(shared, backup);
                output.WriteLine($"Recovery backup: {backup}");
                return 0;
            }
            var id = RepositoryInitializer.ResolveWorkspaceId(directory);
            var registry = KnowledgeWorkspaceRegistry.Discover(directory);
            var result = args[1] == "migrate"
                ? KnowledgeBaselineMigration.Run(registry, id, shared)
                : KnowledgeBaselineMigration.Verify(registry, id, shared);
            output.WriteLine($"Verified {result.Documents} documents, {result.Relationships} relationships, and {result.Reviews} local reviews.");
            output.WriteLine($"Recovery backup: {result.BackupPath}");
            output.WriteLine($"Baseline fingerprint: {result.Fingerprint}");
            return 0;
        }
        catch (Exception exception) when (exception is InitializationException or IOException or InvalidDataException
            or InvalidOperationException or UnauthorizedAccessException or SqliteException)
        {
            error.WriteLine($"Knowledge migration failed: {exception.Message}");
            return 1;
        }
    }
}
