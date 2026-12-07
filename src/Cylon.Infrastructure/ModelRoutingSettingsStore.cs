using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.ModelRouting;
using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure;

public sealed class ModelRoutingConfigurationException(string message) : Exception(message);

public sealed class ModelRoutingSettingsStore(string path, string databasePath, TimeProvider clock)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly ModelRoutingSettings Defaults = new(null, null, null, null, false);

    public Snapshot Read()
    {
        using var connection = OpenJournal();
        using var transaction = connection.BeginTransaction(deferred: false);
        var snapshot = ReadCurrent(transaction);
        transaction.Commit();
        return snapshot;
    }

    public async Task<T?> WithVersionAsync<T>(int expectedVersion, Func<Task<T>> action) where T : class
    {
        using var connection = OpenJournal();
        using var transaction = connection.BeginTransaction(deferred: false);
        var snapshot = ReadCurrent(transaction);
        var result = snapshot.Version == expectedVersion ? await action() : null;
        transaction.Commit();
        return result;
    }

    public Snapshot? Update(ModelRoutingSettings settings, int expectedVersion, CallerAttribution caller)
    {
        using var connection = OpenJournal();
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = ReadCurrent(transaction);
        Snapshot? result = null;
        if (current.Version == expectedVersion)
        {
            result = current;
            if (current.Settings != settings)
            {
                var json = JsonSerializer.Serialize(settings, JsonOptions) + Environment.NewLine;
                WriteFile(json, overwrite: true);
                result = new(settings, RecordVersion(transaction, json, caller));
            }
        }
        transaction.Commit();
        return result;
    }

    private SqliteConnection OpenJournal()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path + ".revisions.sqlite", Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS routing_revisions (
                    version INTEGER PRIMARY KEY, digest TEXT NOT NULL,
                    caller_kind TEXT, caller_label TEXT, changed_at TEXT NOT NULL)
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private Snapshot ReadCurrent(SqliteTransaction transaction)
    {
        if (!File.Exists(path))
        {
            var initial = ImportLegacySettings();
            WriteFile(JsonSerializer.Serialize(initial, JsonOptions), overwrite: false);
        }
        var json = File.ReadAllText(path);
        return new(Parse(json, path), RecordVersion(transaction, json, null));
    }

    private int RecordVersion(SqliteTransaction transaction, string json, CallerAttribution? caller)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT version, digest FROM routing_revisions ORDER BY version DESC LIMIT 1";
        var version = 1;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                version = reader.GetInt32(0);
                if (reader.GetString(1) == digest)
                    return version;
                version = checked(version + 1);
            }
        }
        command.CommandText = "INSERT INTO routing_revisions VALUES ($version, $digest, $kind, $label, $time)";
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$digest", digest);
        command.Parameters.AddWithValue("$kind", (object?)caller?.Kind.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$label", (object?)caller?.Label ?? DBNull.Value);
        command.Parameters.AddWithValue("$time", clock.GetUtcNow().ToString("O"));
        command.ExecuteNonQuery();
        return version;
    }

    private ModelRoutingSettings ImportLegacySettings()
    {
        const string suffix = ".model-routing.sqlite";
        var projects = databasePath + ".projects";
        var files = Directory.Exists(projects)
            ? Directory.GetFiles(projects, "*.sqlite" + suffix) : [];
        var sources = new Dictionary<string, ModelRoutingSettings>();
        foreach (var file in files.Append(databasePath + suffix).Where(File.Exists))
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT settings FROM model_routing_settings_revisions ORDER BY version DESC LIMIT 1";
            sources[file] = command.ExecuteScalar() is string json ? Parse(json, file) : Defaults;
        }
        if (sources.Values.Distinct().Skip(1).Any())
            throw new ModelRoutingConfigurationException(
                $"Project routes differ. Choose settings from {string.Join(", ", sources.Keys)} and save them in '{path}'.");
        return sources.Values.FirstOrDefault() ?? Defaults;
    }

    private static ModelRoutingSettings Parse(string json, string source)
    {
        try
        {
            return JsonSerializer.Deserialize<ModelRoutingSettings>(json, JsonOptions) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new ModelRoutingConfigurationException($"Invalid model routing JSON in '{source}'.");
        }
    }

    private void WriteFile(string json, bool overwrite)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public sealed record Snapshot(ModelRoutingSettings Settings, int Version);
}
