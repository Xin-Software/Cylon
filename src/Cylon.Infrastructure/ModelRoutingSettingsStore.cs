using System.Text.Json;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.ModelRouting;
using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure;

public sealed class ModelRoutingSettingsStore
{
    private readonly string _connectionString;
    private readonly TimeProvider _timeProvider;

    public ModelRoutingSettingsStore(string path, TimeProvider timeProvider)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 30
        }.ToString();
        _timeProvider = timeProvider;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS model_routing_settings_revisions (
                version INTEGER PRIMARY KEY,
                settings TEXT NOT NULL,
                caller_kind TEXT NOT NULL,
                caller_label TEXT,
                changed_at TEXT NOT NULL
            )
            """;
        command.ExecuteNonQuery();
    }

    public Snapshot Read()
    {
        using var connection = Open();
        return ReadSnapshot(connection, null);
    }

    public async Task<T?> WithVersionAsync<T>(int expectedVersion, Func<Task<T>> action) where T : class
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var current = ReadSnapshot(connection, transaction);
        if (current.Version != expectedVersion)
            return null;

        // Keep the settings snapshot stable until the work item write finishes.
        return await action();
    }

    public Snapshot? Update(ModelRoutingSettings settings, int expectedVersion, CallerAttribution caller)
    {
        using var connection = Open();
        // Acquire the writer lock before reading the version so different hosts cannot accept the same change.
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = ReadSnapshot(connection, transaction);
        if (current.Version != expectedVersion)
            return null;
        if (current.Settings == settings)
            return current;

        var updated = new Snapshot(settings, checked(current.Version + 1));
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO model_routing_settings_revisions
                (version, settings, caller_kind, caller_label, changed_at)
            VALUES ($version, $settings, $kind, $label, $time)
            """;
        command.Parameters.AddWithValue("$version", updated.Version);
        command.Parameters.AddWithValue("$settings", JsonSerializer.Serialize(settings));
        command.Parameters.AddWithValue("$kind", caller.Kind.ToString());
        command.Parameters.AddWithValue("$label", (object?)caller.Label ?? DBNull.Value);
        command.Parameters.AddWithValue("$time", _timeProvider.GetUtcNow().ToString("O"));
        command.ExecuteNonQuery();
        transaction.Commit();
        return updated;
    }

    private static Snapshot ReadSnapshot(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT version, settings FROM model_routing_settings_revisions
            ORDER BY version DESC LIMIT 1
            """;
        using var data = command.ExecuteReader();
        if (!data.Read())
            return new Snapshot(new ModelRoutingSettings(null, null, null, null, false), 1);

        var settings = JsonSerializer.Deserialize<ModelRoutingSettings>(data.GetString(1))
            ?? throw new InvalidDataException("The model routing settings are empty.");
        return new Snapshot(settings, data.GetInt32(0));
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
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

    public sealed record Snapshot(ModelRoutingSettings Settings, int Version);
}
