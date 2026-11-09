namespace Cylon.Infrastructure.Persistence;

public static class SqliteDatabaseInitializer
{
    public static void Initialize(string path) => _ = new SqliteDatabase(path);
}
