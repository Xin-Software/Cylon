using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cylon.Tests.Api;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly bool _deleteDatabaseOnDispose;
    private readonly string? _previousDatabasePath;
    private readonly string? _previousKnowledgePath;
    private readonly string? _previousEmbeddingWorker;
    private readonly string? _previousControlToken;
    private readonly string? _previousBrowserActorId;
    private readonly string? _previousAgentActorId;
    private readonly string? _previousRepositoryConfigPath;

    public ApiFactory(
        string? databasePath = null,
        string environment = "Development",
        bool deleteDatabaseOnDispose = true,
        string? knowledgePath = null,
        string? controlToken = null,
        string? browserActorId = null,
        string? agentActorId = null,
        string? repositoryConfigPath = null)
    {
        DatabasePath = databasePath ?? Path.Combine(
            AppContext.BaseDirectory,
            $"api-{Guid.NewGuid():N}.sqlite");
        Environment = environment;
        _deleteDatabaseOnDispose = deleteDatabaseOnDispose;
        _previousDatabasePath = System.Environment.GetEnvironmentVariable("Cylon__Api__DatabasePath");
        _previousKnowledgePath = System.Environment.GetEnvironmentVariable("Cylon__Knowledge__CorpusPath");
        _previousEmbeddingWorker = System.Environment.GetEnvironmentVariable("Cylon__Knowledge__EnableEmbeddingWorker");
        _previousControlToken = System.Environment.GetEnvironmentVariable("Cylon__Api__ControlToken");
        _previousBrowserActorId = System.Environment.GetEnvironmentVariable("Cylon__Api__BrowserActorId");
        _previousAgentActorId = System.Environment.GetEnvironmentVariable("Cylon__Api__AgentActorId");
        _previousRepositoryConfigPath =
            System.Environment.GetEnvironmentVariable("Cylon__Api__RepositoryConfigPath");
        System.Environment.SetEnvironmentVariable("Cylon__Api__DatabasePath", DatabasePath);
        System.Environment.SetEnvironmentVariable(
            "Cylon__Knowledge__CorpusPath",
            knowledgePath ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "knowledge")));
        System.Environment.SetEnvironmentVariable("Cylon__Knowledge__EnableEmbeddingWorker", "false");
        System.Environment.SetEnvironmentVariable("Cylon__Api__ControlToken", controlToken);
        System.Environment.SetEnvironmentVariable("Cylon__Api__BrowserActorId", browserActorId);
        System.Environment.SetEnvironmentVariable("Cylon__Api__AgentActorId", agentActorId);
        System.Environment.SetEnvironmentVariable("Cylon__Api__RepositoryConfigPath", repositoryConfigPath);
    }

    public string DatabasePath { get; }
    public string Environment { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
    }

    protected override void ConfigureClient(HttpClient client)
    {
        client.DefaultRequestHeaders.TryAddWithoutValidation("Origin", "http://localhost");
    }

    public HttpClient CreateClientWithoutOrigin()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Remove("Origin");
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            System.Environment.SetEnvironmentVariable("Cylon__Api__DatabasePath", _previousDatabasePath);
            System.Environment.SetEnvironmentVariable("Cylon__Knowledge__CorpusPath", _previousKnowledgePath);
            System.Environment.SetEnvironmentVariable("Cylon__Knowledge__EnableEmbeddingWorker", _previousEmbeddingWorker);
            System.Environment.SetEnvironmentVariable("Cylon__Api__ControlToken", _previousControlToken);
            System.Environment.SetEnvironmentVariable("Cylon__Api__BrowserActorId", _previousBrowserActorId);
            System.Environment.SetEnvironmentVariable("Cylon__Api__AgentActorId", _previousAgentActorId);
            System.Environment.SetEnvironmentVariable(
                "Cylon__Api__RepositoryConfigPath",
                _previousRepositoryConfigPath);
            if (_deleteDatabaseOnDispose && File.Exists(DatabasePath))
                File.Delete(DatabasePath);
        }
    }
}
