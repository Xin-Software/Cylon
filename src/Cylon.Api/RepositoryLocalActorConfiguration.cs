using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cylon.Api;

internal static class RepositoryLocalActorConfiguration
{
    public static Guid? ReadBrowserActorId(string path)
    {
        JsonDocument configuration;
        try
        {
            configuration = JsonDocument.Parse(File.ReadAllBytes(path));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        using (configuration)
        {
            if (configuration.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("The repository configuration must be a JSON object.");
            if (!configuration.RootElement.TryGetProperty("browserActorId", out var actorId))
                return null;

            if (actorId.ValueKind == JsonValueKind.String
                && actorId.TryGetGuid(out var parsedActorId)
                && parsedActorId != Guid.Empty)
                return parsedActorId;

            throw new JsonException("The browserActorId configuration value must be a nonempty GUID.");
        }
    }

    public static void WriteBrowserActorId(string path, Guid actorId)
    {
        if (actorId == Guid.Empty)
            throw new ArgumentException("The browser actor ID must not be empty.", nameof(actorId));

        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);

        JsonObject configuration;
        try
        {
            configuration = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                ?? throw new JsonException("The repository configuration must be a JSON object.");
        }
        catch (FileNotFoundException)
        {
            configuration = new JsonObject();
        }
        catch (DirectoryNotFoundException)
        {
            configuration = new JsonObject();
        }
        configuration["browserActorId"] = actorId.ToString("D");

        var temporaryPath = Path.Combine(directory, $".config-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryPath, configuration.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true
            }));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
