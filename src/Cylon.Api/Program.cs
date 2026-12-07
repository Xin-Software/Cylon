using System.Net;
using System.Text.Json.Nodes;
using Cylon.Application.Auditing;
using Cylon.Application.Knowledge;
using Cylon.Application.WorkItems;
using Cylon.Api;
using Cylon.Api.Knowledge;
using Cylon.Api.ModelRouting;
using Cylon.Api.Plans;
using Cylon.Api.Projects;
using Cylon.Api.WorkItems;
using Cylon.Api.WorkActors;
using Cylon.Domain;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Knowledge;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Json;
using Scalar.AspNetCore;
using Xin.Libs.Framework;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();
var addressFile = LocalApiConfiguration.GetAddressFile(builder.Configuration);
try
{
    if (addressFile is not null)
    {
        builder.Logging.ClearProviders();
        ApiProcessLifetime.Detach();
    }

    var ports = LocalApiConfiguration.GetPorts(builder.Configuration);
    var controlToken = LocalApiConfiguration.GetControlToken(builder.Configuration);
    builder.WebHost.ConfigureKestrel(options =>
    {
        foreach (var port in ports)
        {
            options.Listen(IPAddress.Loopback, port);
            if (port != 0)
                options.Listen(IPAddress.IPv6Loopback, port);
        }
    });

    var databasePath = LocalApiConfiguration.GetDatabasePath(builder.Configuration);
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
    var hostMode = builder.Configuration.GetValue<bool>("Cylon:Api:HostMode");
    if (hostMode)
        {
        builder.Services.AddSingleton(_ => new ProjectRegistry(Path.GetFullPath(databasePath) + ".projects.sqlite"));
        builder.Services.AddSingleton(_ => new CentralKnowledgeWorkspaces(databasePath));
    }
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
    builder.Services.AddHttpClient("KnowledgeEmbedding");
    builder.Services.AddHttpClient("TelemetryStorage", client => client.Timeout = TimeSpan.FromSeconds(10))
        .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    builder.Services.AddSingleton<IKnowledgeEmbeddingService>(provider =>
        new OllamaKnowledgeEmbeddingService(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient("KnowledgeEmbedding"),
            embeddingEndpoint,
            embeddingModel));
    builder.Services.AddSingleton(_ =>
    {
        if (builder.Configuration.GetValue<bool>("Cylon:Api:HostMode"))
            return new KnowledgeWorkspaceRegistry(null);
        return builder.Configuration["Cylon:Api:WorkspaceRoot"] is { Length: > 0 } mainRoot
            ? new KnowledgeWorkspaceRegistry(mainRoot)
            : KnowledgeWorkspaceRegistry.Discover(builder.Environment.ContentRootPath);
    });
    builder.Services.AddScoped<KnowledgeWorkspaceSelection>();
    builder.Services.AddScoped<ProjectSelection>();
    builder.Services.AddSingleton(new KnowledgeWorkspaceAccess(databasePath));
    var modelRoutingSettingsPath = builder.Configuration["Cylon:Api:ModelRoutingSettingsPath"];
    if (string.IsNullOrWhiteSpace(modelRoutingSettingsPath))
    {
        var dataDirectory = Environment.GetEnvironmentVariable("CYLON_HOME");
        if (string.IsNullOrWhiteSpace(dataDirectory))
            dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cylon");
        modelRoutingSettingsPath = Path.Combine(dataDirectory, "model-routing.json");
    }
    builder.Services.AddSqlitePersistence(databasePath, sp => sp.GetRequiredService<KnowledgeWorkspaceSelection>().Workspace,
        sp => hostMode ? sp.GetRequiredService<ProjectSelection>().ProjectId : Guid.Empty, modelRoutingSettingsPath);
    builder.Services
        .AddApplicationFrameworkServices()
        .AddApplicationFrameworkMiddleware()
        .AddCommandHandlersFromAssembly(typeof(CreateWorkItemHandler).Assembly)
        .AddQueryHandlersFromAssembly(typeof(GetWorkItemHandler).Assembly)
        .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
    builder.Services.AddScoped<IAfterCommitActions, AfterCommitActions>();
    builder.Services.AddSingleton<WorkItemChangesBroadcaster>();
    builder.Services.AddKeyedScoped<IEventHandler, WorkItemChangesEventHandler>(typeof(WorkDomainEvent));
    builder.Services.AddScoped<KnowledgeIndexingProcessor>();
    if (builder.Configuration.GetValue("Cylon:Knowledge:EnableEmbeddingWorker", true))
        builder.Services.AddHostedService<KnowledgeIndexingBackgroundService>();
    builder.Services.AddOpenApi("v1", options =>
    {
        if (hostMode)
            options.AddOperationTransformer((operation, context, _) =>
            {
                var path = new PathString("/" + context.Description.RelativePath?.Split('?')[0]);
                if (ProjectSelectionMiddleware.IsProjectScoped(path))
                {
                    operation.Parameters ??= [];
                    operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
                    {
                        Name = ProjectSelection.Header,
                        In = Microsoft.OpenApi.ParameterLocation.Header,
                        Required = true,
                        Schema = new Microsoft.OpenApi.OpenApiSchema { Type = Microsoft.OpenApi.JsonSchemaType.String, Format = "uuid" },
                        Description = "The stable ID of the registered project."
                    });
                }
                return Task.CompletedTask;
            });
        options.AddSchemaTransformer((schema, context, _) =>
        {
            if (context.JsonTypeInfo.Type == typeof(CallerAttributionRequest))
            {
                var properties = schema.Properties!;
                properties["kind"] = new Microsoft.OpenApi.OpenApiSchema
                {
                    Type = Microsoft.OpenApi.JsonSchemaType.String,
                    Enum = [JsonValue.Create("human")!, JsonValue.Create("agent")!],
                    Description = "Caller kind must be lowercase human or agent."
                };
                properties["label"] = new Microsoft.OpenApi.OpenApiSchema
                {
                    Type = Microsoft.OpenApi.JsonSchemaType.String,
                    // This matches the Unicode whitespace set used by string.IsNullOrWhiteSpace.
                    Pattern = @"[^\u0009-\u000D\u0020\u0085\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]",
                    Description = "An optional nonblank caller label."
                };
            }

            return Task.CompletedTask;
        });
    });

    await using var app = builder.Build();
    app.UseMiddleware<LocalApiBoundaryMiddleware>();
    app.Use(async (context, next) =>
    {
        try
        {
            await next(context);
        }
        catch (ModelRoutingConfigurationException error) when (!context.Response.HasStarted)
        {
            await ApiProblems.Create(context, 500, "invalid_model_routing_settings", error.Message).ExecuteAsync(context);
        }
    });
    if (hostMode)
        app.UseMiddleware<ProjectSelectionMiddleware>();
    app.UseBlazorFrameworkFiles();
    app.UseStaticFiles();
    app.UseRouting();
    app.MapStaticAssets();
    app.MapOpenApi();
    app.MapOpenApi("/openapi");
    app.MapScalarApiReference();
    app.MapWorkItemsEndpoints();
    app.MapTelemetryQueryEndpoints();
    app.MapGet("/api/workspaces/main", KnowledgeWorkspaceEndpoints.GetMain)
        .Produces<Cylon.Application.Contracts.Knowledge.KnowledgeWorkspaceIdentity>()
        .WithSummary("Read the main knowledge workspace ID")
        .WithDescription("Returns the main knowledge workspace ID for workspace-scoped requests.")
        .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
        .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
        .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
        .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
    if (hostMode)
        app.MapCentralKnowledgeWorkspaces();
    app.MapKnowledgeEndpoints();
    app.MapPlansEndpoints();
    if (hostMode)
        app.MapProjectEndpoints();
    app.MapModelRoutingEndpoints();
    app.MapWorkActorsEndpoints();
    app.MapLocalApiControlEndpoints(controlToken);
    app.MapGet("/api/{**path}", () => Results.NotFound()).ExcludeFromDescription();
    app.MapFallbackToFile("/", "index.html");
    app.MapFallbackToFile("/work-items", "index.html");
    app.MapFallbackToFile("/projects", "index.html");
    app.MapFallbackToFile("/projects/{slug}", "index.html");
    app.MapFallbackToFile("/projects/{slug}/knowledge", "index.html");
    app.MapFallbackToFile("/projects/{slug}/settings/model-routing", "index.html");
    app.MapFallbackToFile("/knowledge", "index.html");
    app.MapFallbackToFile("/telemetry", "index.html");
    app.MapFallbackToFile("/settings/model-routing", "index.html");

    if (addressFile is null)
    {
        app.Run();
    }
    else
    {
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?.SingleOrDefault(value =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttp
            && uri.Host == "127.0.0.1"
            && uri.Port is > 0 and <= 65535);
        if (address is null)
            throw new InvalidOperationException("Kestrel did not report its bound IPv4 loopback address.");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(addressFile))!);
        var temporaryAddressFile = $"{addressFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryAddressFile, address);
            File.Move(temporaryAddressFile, addressFile, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryAddressFile);
        }

        await app.WaitForShutdownAsync();
        await app.StopAsync();
    }
}
catch (Exception exception) when (addressFile is not null)
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(addressFile))!);
    var errorFile = $"{addressFile}.error";
    var temporaryErrorFile = $"{errorFile}.{Guid.NewGuid():N}.tmp";
    try
    {
        await File.WriteAllTextAsync(temporaryErrorFile, exception.Message);
        File.Move(temporaryErrorFile, errorFile, overwrite: true);
    }
    finally
    {
        File.Delete(temporaryErrorFile);
    }

    Environment.ExitCode = 1;
}

public partial class Program { }
