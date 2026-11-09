using System.Net;
using Cylon.Application.Auditing;
using Cylon.Application.WorkItems;
using Cylon.Api;
using Cylon.Api.WorkItems;
using Cylon.Api.Plans;
using Cylon.Infrastructure;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Xin.Libs.Framework;

var builder = WebApplication.CreateBuilder(args);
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

    await using var app = builder.Build();
    app.UseMiddleware<LocalApiBoundaryMiddleware>();
    app.UseBlazorFrameworkFiles();
    app.UseStaticFiles();
    app.MapOpenApi();
    app.MapWorkItemsEndpoints();
    app.MapPlansEndpoints();
    app.MapLocalApiControlEndpoints(controlToken);
    app.MapGet("/api/{**path}", () => Results.NotFound());
    app.MapFallbackToFile("/", "index.html");
    app.MapFallbackToFile("/work-items", "index.html");
    app.MapFallbackToFile("/plans", "index.html");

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
