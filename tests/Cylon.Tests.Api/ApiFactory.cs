using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cylon.Tests.Api;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly bool _deleteDatabaseOnDispose;
    private readonly string? _previousDatabasePath;

    public ApiFactory(string? databasePath = null, string environment = "Development", bool deleteDatabaseOnDispose = true)
    {
        DatabasePath = databasePath ?? Path.Combine(
            AppContext.BaseDirectory,
            $"api-{Guid.NewGuid():N}.sqlite");
        Environment = environment;
        _deleteDatabaseOnDispose = deleteDatabaseOnDispose;
        _previousDatabasePath = System.Environment.GetEnvironmentVariable("Cylon__Api__DatabasePath");
        System.Environment.SetEnvironmentVariable("Cylon__Api__DatabasePath", DatabasePath);
    }

    public string DatabasePath { get; }
    public string Environment { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            System.Environment.SetEnvironmentVariable("Cylon__Api__DatabasePath", _previousDatabasePath);
            if (_deleteDatabaseOnDispose && File.Exists(DatabasePath))
                File.Delete(DatabasePath);
        }
    }
}
