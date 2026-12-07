using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.ModelRouting;

namespace Cylon.Infrastructure;

public sealed class ModelRoutingSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly SemaphoreSlim WriteLock = new(1, 1);
    private readonly string _path;

    public ModelRoutingSettingsStore(string path, TimeProvider timeProvider)
    {
        _path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
    }

    public Snapshot Read()
    {
        if (!File.Exists(_path))
            return CreateSnapshot(new ModelRoutingSettings(null, null, null, null, false));

        var json = File.ReadAllText(_path);
        try
        {
            var settings = JsonSerializer.Deserialize<ModelRoutingSettings>(json, JsonOptions)
                ?? throw new JsonException("The model routing settings are empty.");
            return new Snapshot(settings, GetVersion(json));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The model routing settings file '{_path}' is invalid JSON.", exception);
        }
    }

    public async Task<T?> WithVersionAsync<T>(string expectedVersion, Func<Task<T>> action) where T : class
    {
        await WriteLock.WaitAsync();
        using var processLock = AcquireProcessLock();
        try
        {
            if (Read().Version != expectedVersion)
                return null;
            return await action();
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public Snapshot? Update(ModelRoutingSettings settings, string expectedVersion, CallerAttribution caller)
    {
        WriteLock.Wait();
        using var processLock = AcquireProcessLock();
        try
        {
            var current = Read();
            if (current.Version != expectedVersion)
                return null;
            if (current.Settings == settings)
                return current;

            var json = JsonSerializer.Serialize(settings, JsonOptions);
            var temporaryPath = _path + ".tmp";
            File.WriteAllText(temporaryPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporaryPath, _path, overwrite: true);
            return new Snapshot(settings, GetVersion(json));
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static Snapshot CreateSnapshot(ModelRoutingSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        return new Snapshot(settings, GetVersion(json));
    }

    private static string GetVersion(string json)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private FileStream AcquireProcessLock()
    {
        var lockPath = _path + ".lock";
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                Thread.Sleep(10);
            }
        }
    }

    public sealed record Snapshot(ModelRoutingSettings Settings, string Version);
}
