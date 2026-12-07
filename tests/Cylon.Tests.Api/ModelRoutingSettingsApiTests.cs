using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Cylon.Tests.Api;

public sealed class ModelRoutingSettingsApiTests
{
    private const string SettingsPath = "/api/settings/model-routing";

    [Fact]
    public async Task Routes_DefaultOff_AndPersistAcrossApiRestarts()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-model-routing-");
        try
        {
            await VerifyPersistedSettingsAsync(Path.Combine(directory.FullName, "work-items.sqlite"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentSavesFromTwoHosts_AcceptOnlyOneChangeForTheSameVersion()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-model-routing-race-");
        try
        {
            var databasePath = Path.Combine(directory.FullName, "work-items.sqlite");
            using var firstHost = new ApiFactory(databasePath, deleteDatabaseOnDispose: false);
            using var firstClient = firstHost.CreateClient();
            using var secondHost = new ApiFactory(databasePath, deleteDatabaseOnDispose: false);
            using var secondClient = secondHost.CreateClient();
            using var firstRead = await firstClient.GetAsync(SettingsPath);
            using var secondRead = await secondClient.GetAsync(SettingsPath);
            var etag = firstRead.Headers.ETag!.Tag;
            Assert.Equal(etag, secondRead.Headers.ETag!.Tag);

            using var start = new Barrier(2);
            var firstWrite = Task.Run(() =>
            {
                start.SignalAndWait();
                return UpdateAsync(firstClient, etag, "first", strict: true);
            });
            var secondWrite = Task.Run(() =>
            {
                start.SignalAndWait();
                return UpdateAsync(secondClient, etag, "second", strict: true);
            });

            using var firstResult = await firstWrite;
            using var secondResult = await secondWrite;
            Assert.Contains(HttpStatusCode.OK, new[] { firstResult.StatusCode, secondResult.StatusCode });
            Assert.Contains(HttpStatusCode.PreconditionFailed, new[] { firstResult.StatusCode, secondResult.StatusCode });
            var winningModel = firstResult.IsSuccessStatusCode ? "first" : "second";
            var stored = await secondClient.GetFromJsonAsync<JsonElement>(SettingsPath);
            Assert.Equal(winningModel, stored.GetProperty("high").GetString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvalidJson_ReturnsAnErrorThatNamesTheSettingsFile()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-model-routing-invalid-");
        try
        {
            var databasePath = Path.Combine(directory.FullName, "work-items.sqlite");
            var settingsPath = databasePath + ".model-routing.json";
            await File.WriteAllTextAsync(settingsPath, "{");
            using var factory = new ApiFactory(databasePath);
            using var client = factory.CreateClient();

            using var response = await client.GetAsync(SettingsPath);

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Contains(settingsPath, await response.Content.ReadAsStringAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExternalFileEdit_MakesPreviouslyReadEtagStale()
    {
        var directory = Directory.CreateTempSubdirectory("cylon-model-routing-external-edit-");
        try
        {
            var databasePath = Path.Combine(directory.FullName, "work-items.sqlite");
            var settingsPath = databasePath + ".model-routing.json";
            using var factory = new ApiFactory(databasePath);
            using var client = factory.CreateClient();
            using var initial = await client.GetAsync(SettingsPath);
            initial.EnsureSuccessStatusCode();

            await File.WriteAllTextAsync(settingsPath,
                "{\"low\":\"manually-edited\",\"medium\":null,\"high\":null,\"veryHigh\":null,\"strictModelEnforcement\":false}");

            using var stale = await UpdateAsync(client, initial.Headers.ETag!.Tag, "attempt", strict: false);
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            Assert.Equal("manually-edited", (await client.GetFromJsonAsync<JsonElement>(SettingsPath)).GetProperty("low").GetString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("same", false)]
    [InlineData("different", false)]
    [InlineData("different", true)]
    public async Task Upgrade_UsesExistingFileOrRequiresConsistentRoutes(string secondModel, bool existing)
    {
        var directory = Directory.CreateTempSubdirectory("cylon-routing-upgrade-");
        try
        {
            var database = Path.Combine(directory.FullName, "work-items.sqlite");
            var projects = Directory.CreateDirectory(database + ".projects");
            foreach (var model in new[] { "same", secondModel })
            {
                var legacy = Path.Combine(projects.FullName, $"{Guid.NewGuid():D}.sqlite.model-routing.sqlite");
                using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={legacy};Pooling=False");
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE model_routing_settings_revisions(version INTEGER, settings TEXT);
                    INSERT INTO model_routing_settings_revisions VALUES (1, $settings);
                    """;
                command.Parameters.AddWithValue("$settings", JsonSerializer.Serialize(new { Low = model }));
                command.ExecuteNonQuery();
            }
            var file = database + ".model-routing.json";
            const string chosen = """{"low":"operator"}""";
            if (existing)
                File.WriteAllText(file, chosen);

            using var factory = new ApiFactory(database);
            using var client = factory.CreateClient();
            using var response = await client.GetAsync(SettingsPath);
            if (secondModel != "same" && !existing)
            {
                Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
                Assert.Contains("Choose settings", await response.Content.ReadAsStringAsync());
                Assert.False(File.Exists(file));
                File.WriteAllText(file, chosen);
                Assert.Equal("operator", (await client.GetFromJsonAsync<JsonElement>(SettingsPath)).GetProperty("low").GetString());
            }
            else
            {
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(existing ? "operator" : "same", result.GetProperty("low").GetString());
                if (existing) Assert.Equal(chosen, File.ReadAllText(file));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task VerifyPersistedSettingsAsync(string databasePath)
    {
        using (var factory = new ApiFactory(databasePath, deleteDatabaseOnDispose: false))
        {
            using var client = factory.CreateClient();
            using var defaults = await client.GetAsync(SettingsPath);
            defaults.EnsureSuccessStatusCode();
            var settings = await defaults.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(settings.GetProperty("strictModelEnforcement").GetBoolean());
            Assert.Equal(JsonValueKind.Null, settings.GetProperty("high").ValueKind);

            using var update = await UpdateAsync(client, defaults.Headers.ETag!.Tag, "model/alias.v2", strict: true);
            update.EnsureSuccessStatusCode();
            using var stale = await UpdateAsync(client, defaults.Headers.ETag.Tag, "other", strict: false);
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using var restarted = new ApiFactory(databasePath);
        using var reopened = restarted.CreateClient();
        using var saved = await reopened.GetAsync(SettingsPath);
        saved.EnsureSuccessStatusCode();
        var stored = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(stored.GetProperty("strictModelEnforcement").GetBoolean());
        Assert.Equal("fast", stored.GetProperty("low").GetString());
        Assert.Equal("balanced", stored.GetProperty("medium").GetString());
        Assert.Equal("model/alias.v2", stored.GetProperty("high").GetString());
        Assert.Equal("deep", stored.GetProperty("veryHigh").GetString());

        using var clear = await UpdateAsync(reopened, saved.Headers.ETag!.Tag, null, strict: true);
        clear.EnsureSuccessStatusCode();
        var cleared = await reopened.GetFromJsonAsync<JsonElement>(SettingsPath);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("high").ValueKind);
        Assert.Equal("balanced", cleared.GetProperty("medium").GetString());
        Assert.True(cleared.GetProperty("strictModelEnforcement").GetBoolean());
    }

    private static async Task<HttpResponseMessage> UpdateAsync(HttpClient client, string etag, string? high, bool strict)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, SettingsPath)
        {
            Content = JsonContent.Create(new
            {
                low = "fast",
                medium = "balanced",
                high,
                veryHigh = "deep",
                strictModelEnforcement = strict,
                attribution = new { kind = "human" }
            })
        };
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        return await client.SendAsync(request);
    }
}
