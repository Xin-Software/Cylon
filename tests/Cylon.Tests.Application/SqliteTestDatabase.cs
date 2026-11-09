namespace Cylon.Tests.Application;

internal sealed class SqliteTestDatabase : IDisposable
{
    public string Path { get; }

    public SqliteTestDatabase()
    {
        Path = System.IO.Path.Combine(AppContext.BaseDirectory, $"cylon-test-{Guid.NewGuid():N}.sqlite");
        using var file = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
            File.Delete(Path + suffix);
    }
}
