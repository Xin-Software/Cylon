using Cylon.Infrastructure.Knowledge;
using Microsoft.Data.Sqlite;

namespace Cylon.Cli;

internal static class KnowledgeMigrationCommand
{
    public static int Run(string directory, bool migrate, TextWriter output, TextWriter error)
    {
        try
        {
            var id = RepositoryInitializer.ResolveWorkspaceId(directory);
            var registry = KnowledgeWorkspaceRegistry.Discover(directory);
            var shared = RepositoryInitializer.ResolveDatabasePath(directory);
            var result = migrate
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
