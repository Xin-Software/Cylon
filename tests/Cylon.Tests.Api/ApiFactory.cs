using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Cylon.Tests.Api;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly bool _deleteDatabaseOnDispose;

    public ApiFactory(string? databasePath = null, string environment = "Development", bool deleteDatabaseOnDispose = true)
    {
        DatabasePath = databasePath ?? Path.Combine(
            AppContext.BaseDirectory,
            $"api-{Guid.NewGuid():N}.sqlite");
        Environment = environment;
        _deleteDatabaseOnDispose = deleteDatabaseOnDispose;
    }

    public string DatabasePath { get; }
    public string Environment { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Cylon:Api:DatabasePath"] = DatabasePath,
                ["Cylon:Api:BrowserActorId"] = "11111111-1111-4111-8111-111111111111",
                ["Cylon:Api:AgentActorId"] = "22222222-2222-4222-8222-222222222222",
                ["urls"] = "http://localhost:5280"
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _deleteDatabaseOnDispose && File.Exists(DatabasePath))
            File.Delete(DatabasePath);
    }
}
