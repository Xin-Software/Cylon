// Requires the .NET 10 SDK and the Microsoft.Data.Sqlite package.
// Run from the repository root:
// dotnet run --file scripts/migrate-task-database.cs -- --destination-offline <source> <destination>
//
// Use .cylon/work-items.sqlite from the legacy checkout as the source.
// Register the central project and open its work item list once to initialize its database.
// Use the project's <project-id>.sqlite file in the central work-items.sqlite.projects directory.
// Stop the destination API and keep it stopped until the tool exits.
// Close other connections to the destination. The tool requires an exclusive SQLite lock.
// The source API can stay online. The tool takes a consistent snapshot with SQLite's backup API.
// Both databases must have schema version 16 and matching task tables, indexes, and triggers.
// The destination must have empty task and audit tables. Back it up before running the tool.
// The tool copies task records and the full audit trail in one transaction.
// It leaves knowledge tables, telemetry, and model routing settings in place.
// A nonzero exit code indicates failure. A successful run prints row counts for each table.

#:property PublishAot=false
#:package Microsoft.Data.Sqlite@10.0.14

using Microsoft.Data.Sqlite;

const long supportedVersion = 16;
string[] taskTables =
[
    "plans", "agent_profiles", "work_actors", "work_items", "work_item_dependencies",
    "work_executions", "work_reviews", "work_item_retrospectives", "audit_entries"
];

if (args is ["--help"] or ["-h"])
{
    PrintUsage(Console.Out);
    return 0;
}

if (args is not ["--destination-offline", var sourceArgument, var destinationArgument])
{
    PrintUsage(Console.Error);
    return 2;
}

string? snapshotDirectory = null;
try
{
    var sourcePath = Path.GetFullPath(sourceArgument);
    var destinationPath = Path.GetFullPath(destinationArgument);
    var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    if (string.Equals(sourcePath, destinationPath, pathComparison))
        throw new InvalidOperationException("Source and destination must be different databases.");

    snapshotDirectory = Directory.CreateTempSubdirectory("cylon-task-migration-").FullName;
    var snapshotPath = Path.Combine(snapshotDirectory, "source.sqlite");

    using (var source = OpenDatabase(sourcePath, SqliteOpenMode.ReadOnly))
    using (var snapshot = OpenDatabase(snapshotPath, SqliteOpenMode.ReadWriteCreate))
        source.BackupDatabase(snapshot);

    using var destination = OpenDatabase(destinationPath, SqliteOpenMode.ReadWrite);
    using var command = destination.CreateCommand();
    command.CommandText = "PRAGMA main.locking_mode = EXCLUSIVE";
    if (!string.Equals(command.ExecuteScalar() as string, "exclusive", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("SQLite could not enable exclusive locking for the destination.");

    command.CommandText = "ATTACH DATABASE $path AS snapshot";
    command.Parameters.AddWithValue("$path", snapshotPath);
    command.ExecuteNonQuery();
    command.Parameters.Clear();

    using var transaction = destination.BeginTransaction();
    command.Transaction = transaction;
    if (Count(command, "PRAGMA main.user_version") != supportedVersion
        || Count(command, "PRAGMA snapshot.user_version") != supportedVersion)
        throw new InvalidOperationException($"Both databases must use Cylon schema version {supportedVersion}.");

    foreach (var table in taskTables)
    {
        if (!ReadTableSchema(command, "main", table).SequenceEqual(ReadTableSchema(command, "snapshot", table)))
            throw new InvalidOperationException($"Source and destination schemas differ for {table}.");
        if (Count(command, $"SELECT COUNT(*) FROM main.{table}") != 0)
            throw new InvalidOperationException($"The destination already contains rows in {table}.");
    }

    var migratedCounts = new Dictionary<string, long>();
    foreach (var table in taskTables)
    {
        var expected = Count(command, $"SELECT COUNT(*) FROM snapshot.{table}");
        command.CommandText = $"INSERT INTO main.{table} SELECT * FROM snapshot.{table}";
        command.ExecuteNonQuery();
        var copied = Count(command, $"SELECT COUNT(*) FROM main.{table}");
        if (copied != expected)
            throw new InvalidOperationException($"Expected {expected} rows in {table}, but found {copied}.");
        migratedCounts.Add(table, copied);
    }

    if (migratedCounts.Values.All(count => count == 0))
        throw new InvalidOperationException("The source contains no task records to migrate.");

    transaction.Commit();
    Console.WriteLine("Task database migration committed.");
    foreach (var (table, count) in migratedCounts)
        Console.WriteLine($"{table}: {count}");
    return 0;
}
catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException
    or ArgumentException or InvalidOperationException)
{
    Console.Error.WriteLine($"Task database migration failed: {exception.Message}");
    return 1;
}
finally
{
    if (snapshotDirectory is not null)
    {
        try
        {
            Directory.Delete(snapshotDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not remove temporary snapshot directory '{snapshotDirectory}': {exception.Message}");
        }
    }
}

static void PrintUsage(TextWriter writer) => writer.WriteLine(
    "Usage: dotnet run --file scripts/migrate-task-database.cs -- --destination-offline <source> <destination>");

static SqliteConnection OpenDatabase(string path, SqliteOpenMode mode)
{
    var connection = new SqliteConnection(new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = mode,
        Pooling = false,
        ForeignKeys = true,
        DefaultTimeout = 1
    }.ToString());
    try
    {
        connection.Open();
        return connection;
    }
    catch
    {
        connection.Dispose();
        throw;
    }
}

static long Count(SqliteCommand command, string sql)
{
    command.CommandText = sql;
    return (long)command.ExecuteScalar()!;
}

static List<(string Type, string Name, string Definition)> ReadTableSchema(
    SqliteCommand command, string database, string table)
{
    command.CommandText = $"""
        SELECT type, name, coalesce(sql, '') FROM {database}.sqlite_schema
        WHERE tbl_name = $table
        ORDER BY type, name
        """;
    command.Parameters.AddWithValue("$table", table);
    try
    {
        using var reader = command.ExecuteReader();
        var definitions = new List<(string Type, string Name, string Definition)>();
        while (reader.Read())
            definitions.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));

        if (!definitions.Any(definition => definition.Type == "table" && definition.Name == table))
            throw new InvalidOperationException($"The {database} database is missing table {table}.");
        return definitions;
    }
    finally
    {
        command.Parameters.Clear();
    }
}
