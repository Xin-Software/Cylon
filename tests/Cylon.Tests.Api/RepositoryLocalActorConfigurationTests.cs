using System.Text.Json;
using Cylon.Api;
using Microsoft.Extensions.Configuration;

namespace Cylon.Tests.Api;

public sealed class RepositoryLocalActorConfigurationTests
{
    [Fact]
    public void WriteBrowserActorId_PreservesUnrelatedProperties()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"cylon-config-{Guid.NewGuid():N}.json");
        var actorId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        File.WriteAllText(path, """{"other":{"retained":true},"browserActorId":"11111111-1111-4111-8111-111111111111"}""");

        try
        {
            RepositoryLocalActorConfiguration.WriteBrowserActorId(path, actorId);

            using var json = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(actorId, json.RootElement.GetProperty("browserActorId").GetGuid());
            Assert.True(json.RootElement.GetProperty("other").GetProperty("retained").GetBoolean());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void GetActors_UsesRepositorySelectionUnlessExplicitConfigurationOverridesIt()
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"cylon-config-{Guid.NewGuid():N}.json");
        var selectedActorId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        File.WriteAllText(path, $$"""{"browserActorId":"{{selectedActorId:D}}"}""");

        try
        {
            var selected = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Cylon:Api:RepositoryConfigPath"] = path
                })
                .Build();
            var overridden = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Cylon:Api:RepositoryConfigPath"] = path,
                    ["Cylon:Api:BrowserActorId"] = "44444444-4444-4444-8444-444444444444"
                })
                .Build();

            Assert.Equal(selectedActorId, LocalApiConfiguration.GetActors(selected).Browser.Value);
            Assert.Equal(
                Guid.Parse("44444444-4444-4444-8444-444444444444"),
                LocalApiConfiguration.GetActors(overridden).Browser.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void GetRepositoryConfigPath_UsesTheDatabaseDirectoryWhenNotExplicit()
    {
        var databasePath = Path.Combine(AppContext.BaseDirectory, "repository", ".cylon", "work-items.sqlite");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cylon:Api:DatabasePath"] = databasePath
            })
            .Build();

        Assert.Equal(
            Path.Combine(Path.GetDirectoryName(databasePath)!, "config.json"),
            LocalApiConfiguration.GetRepositoryConfigPath(configuration));
    }

    [Fact]
    public void GetRepositoryConfigPath_RejectsAnExplicitRelativePath()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cylon:Api:RepositoryConfigPath"] = ".cylon/config.json"
            })
            .Build();

        Assert.Throws<InvalidOperationException>(
            () => LocalApiConfiguration.GetRepositoryConfigPath(configuration));
    }
}
