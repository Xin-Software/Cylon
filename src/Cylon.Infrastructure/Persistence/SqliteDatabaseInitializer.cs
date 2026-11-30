namespace Cylon.Infrastructure.Persistence;

public static class SqliteDatabaseInitializer
{
    public static void InitializeShared(string path) => _ = new SqliteDatabase(path, workspaceKnowledge: true);

    public static void Initialize(string path) => _ = new SqliteDatabase(path);
}
