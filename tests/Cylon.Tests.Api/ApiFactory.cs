using System.Diagnostics;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Infrastructure.Knowledge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Cylon.Tests.Api;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    internal string WorkspaceRoot { get; } = Directory.CreateTempSubdirectory("cylon-api-workspace-").FullName;
    internal KnowledgeWorkspaceRegistry Registry { get; }
    internal KnowledgeWorkspace MainWorkspace { get; }
    private readonly bool _deleteDatabaseOnDispose;
    private readonly string? _previousDatabasePath;
    private readonly string? _previousHostMode;
    private readonly string? _previousKnowledgePath;
    private readonly string? _previousEmbeddingWorker;
    private readonly string? _previousControlToken;
    private readonly string? _previousBrowserActorId;
    private readonly string? _previousAgentActorId;
    private readonly string? _previousRepositoryConfigPath;
    private readonly string? _previousModelRoutingPath;

    public ApiFactory(
        string? databasePath = null,
        string environment = "Development",
        bool deleteDatabaseOnDispose = true,
        string? knowledgePath = null,
        string? controlToken = null,
        string? browserActorId = null,
        string? agentActorId = null,
        string? repositoryConfigPath = null,
        bool hostMode = false)
    {
        Git("init", "--quiet", "--initial-branch=main");
        Registry = new KnowledgeWorkspaceRegistry(WorkspaceRoot);
        MainWorkspace = Registry.Register(WorkspaceRoot);
        DatabasePath = databasePath ?? Path.Combine(
            AppContext.BaseDirectory,
            $"api-{Guid.NewGuid():N}.sqlite");
        Environment = environment;
        _deleteDatabaseOnDispose = deleteDatabaseOnDispose;
        _previousHostMode = System.Environment.GetEnvironmentVariable("Cylon__Api__HostMode");
        System.Environment.SetEnvironmentVariable("Cylon__Api__HostMode", hostMode ? "true" : "false");
        _previousDatabasePath = System.Environment.GetEnvironmentVariable("Cylon__Api__DatabasePath");
        _previousKnowledgePath = System.Environment.GetEnvironmentVariable("Cylon__Knowledge__CorpusPath");
        _previousEmbeddingWorker = System.Environment.GetEnvironmentVariable("Cylon__Knowledge__EnableEmbeddingWorker");
        _previousControlToken = System.Environment.GetEnvironmentVariable("Cylon__Api__ControlToken");
        _previousBrowserActorId = System.Environment.GetEnvironmentVariable("Cylon__Api__BrowserActorId");
        _previousAgentActorId = System.Environment.GetEnvironmentVariable("Cylon__Api__AgentActorId");
        _previousRepositoryConfigPath =
            System.Environment.GetEnvironmentVariable("Cylon__Api__RepositoryConfigPath");
        _previousModelRoutingPath = System.Environment.GetEnvironmentVariable("Cylon__Api__ModelRoutingSettingsPath");
        System.Environment.SetEnvironmentVariable("Cylon__Api__DatabasePath", DatabasePath);
        System.Environment.SetEnvironmentVariable(
            "Cylon__Knowledge__CorpusPath",
            knowledgePath ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "knowledge")));
        System.Environment.SetEnvironmentVariable("Cylon__Knowledge__EnableEmbeddingWorker", "false");
        System.Environment.SetEnvironmentVariable("Cylon__Api__ControlToken", controlToken);
        System.Environment.SetEnvironmentVariable("Cylon__Api__BrowserActorId", browserActorId);
        System.Environment.SetEnvironmentVariable("Cylon__Api__AgentActorId", agentActorId);
        System.Environment.SetEnvironmentVariable("Cylon__Api__RepositoryConfigPath", repositoryConfigPath);
        System.Environment.SetEnvironmentVariable("Cylon__Api__ModelRoutingSettingsPath", DatabasePath + ".model-routing.json");
    }

    internal IServiceScope CreateKnowledgeScope()
    {
        if (!File.Exists(MainWorkspace.DatabasePath))
            KnowledgeWorkspaceBootstrap.Initialize(Registry, MainWorkspace.Id);
        var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<KnowledgeWorkspaceSelection>().Workspace = MainWorkspace;
        return scope;
    }

    public string DatabasePath { get; }
    public string Environment { get; }

    internal void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = WorkspaceRoot, UseShellExecute = false };
        foreach (var argument in args)
            start.ArgumentList.Add(argument);
        using var git = Process.Start(start)!;
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
        builder.ConfigureServices(services => services.AddSingleton(Registry));
    }

    protected override void ConfigureClient(HttpClient client)
    {
        client.DefaultRequestHeaders.Add(KnowledgeWorkspaceIdentity.Header, MainWorkspace.Id.ToString("D"));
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
            System.Environment.SetEnvironmentVariable("Cylon__Api__HostMode", _previousHostMode);
            System.Environment.SetEnvironmentVariable("Cylon__Api__DatabasePath", _previousDatabasePath);
            System.Environment.SetEnvironmentVariable("Cylon__Knowledge__CorpusPath", _previousKnowledgePath);
            System.Environment.SetEnvironmentVariable("Cylon__Knowledge__EnableEmbeddingWorker", _previousEmbeddingWorker);
            System.Environment.SetEnvironmentVariable("Cylon__Api__ControlToken", _previousControlToken);
            System.Environment.SetEnvironmentVariable("Cylon__Api__BrowserActorId", _previousBrowserActorId);
            System.Environment.SetEnvironmentVariable("Cylon__Api__AgentActorId", _previousAgentActorId);
            System.Environment.SetEnvironmentVariable(
                "Cylon__Api__RepositoryConfigPath",
                _previousRepositoryConfigPath);
            System.Environment.SetEnvironmentVariable("Cylon__Api__ModelRoutingSettingsPath", _previousModelRoutingPath);
            if (Directory.Exists(WorkspaceRoot))
                Directory.Delete(WorkspaceRoot, recursive: true);
            if (_deleteDatabaseOnDispose)
            {
                File.Delete(DatabasePath + ".model-routing.json");
                File.Delete(DatabasePath + ".model-routing.json.revisions.sqlite");
            }
            if (_deleteDatabaseOnDispose && File.Exists(DatabasePath))
                File.Delete(DatabasePath);
            if (_deleteDatabaseOnDispose && Directory.Exists(DatabasePath + ".projects"))
                Directory.Delete(DatabasePath + ".projects", recursive: true);
            if (_deleteDatabaseOnDispose && File.Exists(DatabasePath + ".projects.sqlite"))
                File.Delete(DatabasePath + ".projects.sqlite");
        }
    }
}
