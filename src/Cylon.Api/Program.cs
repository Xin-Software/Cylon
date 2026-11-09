using System.Net;
using Cylon.Application.Auditing;
using Cylon.Application.WorkItems;
using Cylon.Api;
using Cylon.Api.WorkItems;
using Cylon.Api.Plans;
using Cylon.Infrastructure;
using Microsoft.AspNetCore.Http.Json;
using Xin.Libs.Framework;

var builder = WebApplication.CreateBuilder(args);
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
var actors = LocalApiConfiguration.GetActors(builder.Configuration);

builder.Services.Configure<JsonOptions>(options =>
{
    options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(
        System.Text.Json.JsonNamingPolicy.CamelCase,
        allowIntegerValues: false));
});
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton(actors);
builder.Services.AddSqlitePersistence(databasePath);
builder.Services
    .AddApplicationFrameworkServices()
    .AddApplicationFrameworkMiddleware()
    .AddCommandHandlersFromAssembly(typeof(CreateWorkItemHandler).Assembly)
    .AddQueryHandlersFromAssembly(typeof(GetWorkItemHandler).Assembly)
    .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
builder.Services.AddScoped<IAfterCommitActions, AfterCommitActions>();
builder.Services.AddOpenApi("v1");

var app = builder.Build();
app.UseMiddleware<LocalApiBoundaryMiddleware>();
app.MapOpenApi();
app.MapWorkItemsEndpoints();
app.MapPlansEndpoints();
app.MapLocalApiControlEndpoints(controlToken);
app.Run();

public partial class Program { }
