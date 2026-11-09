using System.Net;
using Cylon.Application.Auditing;
using Cylon.Application.Knowledge;
using Cylon.Application.WorkItems;
using Cylon.Api;
using Cylon.Api.Knowledge;
using Cylon.Api.WorkItems;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Knowledge;
using Microsoft.AspNetCore.Http.Json;
using Xin.Libs.Framework;

var builder = WebApplication.CreateBuilder(args);
var ports = LocalApiConfiguration.GetPorts(builder.Configuration);
builder.WebHost.ConfigureKestrel(options =>
{
    foreach (var port in ports)
    {
        options.Listen(IPAddress.Loopback, port);
        options.Listen(IPAddress.IPv6Loopback, port);
    }
});

var databasePath = LocalApiConfiguration.GetDatabasePath(builder.Configuration);
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
var actors = LocalApiConfiguration.GetActors(builder.Configuration);
var knowledgePath = builder.Configuration["Cylon:Knowledge:CorpusPath"] ?? Path.GetFullPath("knowledge");
var embeddingEndpoint = new Uri(
    builder.Configuration["Cylon:Knowledge:EmbeddingEndpoint"] ?? "http://127.0.0.1:11434",
    UriKind.Absolute);
var embeddingModel = builder.Configuration["Cylon:Knowledge:EmbeddingModel"] ?? "nomic-embed-text:latest";

builder.Services.Configure<JsonOptions>(options =>
{
    options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(
        System.Text.Json.JsonNamingPolicy.CamelCase,
        allowIntegerValues: false));
});
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton(actors);
builder.Services.AddSingleton(new KnowledgeCorpusOptions(knowledgePath));
builder.Services.AddHttpClient("KnowledgeEmbedding");
builder.Services.AddSingleton<IKnowledgeEmbeddingService>(provider =>
    new OllamaKnowledgeEmbeddingService(
        provider.GetRequiredService<IHttpClientFactory>().CreateClient("KnowledgeEmbedding"),
        embeddingEndpoint,
        embeddingModel));
builder.Services.AddSqlitePersistence(databasePath);
builder.Services
    .AddApplicationFrameworkServices()
    .AddApplicationFrameworkMiddleware()
    .AddCommandHandlersFromAssembly(typeof(CreateWorkItemHandler).Assembly)
    .AddQueryHandlersFromAssembly(typeof(GetWorkItemHandler).Assembly)
    .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
builder.Services.AddScoped<IAfterCommitActions, AfterCommitActions>();
builder.Services.AddScoped<KnowledgeIndexingProcessor>();
if (builder.Configuration.GetValue("Cylon:Knowledge:EnableEmbeddingWorker", true))
    builder.Services.AddHostedService<KnowledgeIndexingBackgroundService>();
builder.Services.AddOpenApi("v1");

var app = builder.Build();
app.UseMiddleware<LocalApiBoundaryMiddleware>();
app.MapOpenApi();
app.MapWorkItemsEndpoints();
app.MapKnowledgeEndpoints();
app.Run();

public partial class Program { }
