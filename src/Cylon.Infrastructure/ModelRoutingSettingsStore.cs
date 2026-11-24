using System.Text.Json;
using Cylon.Application.Contracts.ModelRouting;

namespace Cylon.Infrastructure;

public sealed class ModelRoutingSettingsStore(string path) : IDisposable
{
    private readonly SemaphoreSlim _writer = new(1, 1);

    public async Task<Snapshot> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            return await JsonSerializer.DeserializeAsync<Snapshot>(file, cancellationToken: cancellationToken)
                ?? throw new InvalidDataException("The model routing settings are empty.");
        }
        catch (FileNotFoundException)
        {
            return new Snapshot(new ModelRoutingSettings(null, null, null, null, false), 1);
        }
    }

    public async Task<Snapshot?> UpdateAsync(
        ModelRoutingSettings settings, int expectedVersion, CancellationToken cancellationToken)
    {
        await _writer.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadAsync(cancellationToken);
            if (current.Version != expectedVersion)
                return null;
            if (current.Settings == settings)
                return current;

            var updated = new Snapshot(settings, checked(current.Version + 1));
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await JsonSerializer.SerializeAsync(file, updated, cancellationToken: cancellationToken);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }

            return updated;
        }
        finally
        {
            _writer.Release();
        }
    }

    public void Dispose() => _writer.Dispose();

    public sealed record Snapshot(ModelRoutingSettings Settings, int Version);
}
