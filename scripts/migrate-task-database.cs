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
// Both databases must match the task tables, indexes, and triggers in Cylon schema version 16.
// The destination must have empty task and audit tables. Back it up before running the tool.
// The tool copies task records and the full audit trail in one transaction.
// It leaves knowledge tables, telemetry, and model routing settings in place.
// A nonzero exit code indicates failure. A successful run prints row counts for each table.

#:property PublishAot=false
#:package Microsoft.Data.Sqlite@10.0.14

using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

const long supportedVersion = 16;
// These SHA-256 fingerprints identify the task schema created by the Cylon API.
// Each fingerprint uses the sorted definitions from sqlite_schema for one task table.
// Keep the order here so referenced records are copied first.
(string Table, string Fingerprint)[] taskSchema =
[
    ("plans", "4D4803C1BA23EEE888D411D9344C676E5EA23EF43C7D9C65DB6D34B4F6CDBB7E"),
    ("agent_profiles", "9A9A66B5541186DDDCB847999BDEC89F243E745596458FC0241357FF19FCC6B8"),
    ("work_actors", "5B03588BC7526F3512D0395E21F039FDB8A5DDC3B3889CC461FAE5983A4FCF27"),
    ("work_items", "BD746585A5C781CB0FC0016C9443825A137C7C5ECA4ABD81EA56F70D9A4994B6"),
    ("work_item_dependencies", "D86B0D444653A59EA6372C732A08B05793B7E428C6605BD81FB6E0F9D02672EA"),
    ("work_executions", "F85E8824B5D596CCD9761F74F7911A95E0002DF73E13EACC56E168C3C8F906CD"),
    ("work_reviews", "8278723764F94D18BC1E6F7709222A0D565DCA5BC37BAAA88B0D66A2140565AF"),
    ("work_item_retrospectives", "F2A283F2E803C0194FED135580EE3FEB827345B81C7C25B2DA6427AE1272E581"),
    ("audit_entries", "88319C847DDCAA32F1390DCFA9F1FDD3A06A885D4D2DCFAB49C478432543976D")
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

    foreach (var (table, expectedFingerprint) in taskSchema)
    {
        if (ReadSchemaFingerprint(command, "snapshot", table) != expectedFingerprint)
            throw new InvalidOperationException($"The source database has an unsupported schema for {table}.");
        if (ReadSchemaFingerprint(command, "main", table) != expectedFingerprint)
            throw new InvalidOperationException($"The destination database has an unsupported schema for {table}.");
        if (Count(command, $"SELECT COUNT(*) FROM main.{table}") != 0)
            throw new InvalidOperationException($"The destination already contains rows in {table}.");
    }

    var migratedCounts = new Dictionary<string, long>();
    foreach (var (table, _) in taskSchema)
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

static string ReadSchemaFingerprint(SqliteCommand command, string database, string table)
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
        var definitions = new List<string>();
        while (reader.Read())
        {
            var sql = reader.GetString(2);
            // Match the SQL normalization used by SqliteDatabase.
            var normalized = string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .TrimEnd(';').ToUpperInvariant();
            definitions.Add($"{reader.GetString(0)}|{reader.GetString(1)}|{normalized}");
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', definitions))));
    }
    finally
    {
        command.Parameters.Clear();
    }
}
