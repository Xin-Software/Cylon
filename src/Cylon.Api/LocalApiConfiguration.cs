using System.Net;
using System.Net.Sockets;
using Cylon.Domain.WorkActors;
using Microsoft.Extensions.Configuration;

namespace Cylon.Api;

internal sealed record LocalActorIds(WorkActorId Browser, WorkActorId Agent);

internal static class LocalApiConfiguration
{
    private static readonly Guid DefaultBrowserActorId =
        Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid DefaultAgentActorId =
        Guid.Parse("22222222-2222-4222-8222-222222222222");

    public static int[] GetPorts(IConfiguration configuration)
    {
        if (configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
            throw new InvalidOperationException("Kestrel endpoint overrides are not allowed.");

        var configuredUrls = configuration["urls"];
        if (string.IsNullOrWhiteSpace(configuredUrls))
            return [5280];

        var ports = new HashSet<int>();
        foreach (var configuredUrl in configuredUrls.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Uri.TryCreate(configuredUrl, UriKind.Absolute, out var uri)
                || !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrEmpty(uri.UserInfo)
                || uri.AbsolutePath != "/"
                || !string.IsNullOrEmpty(uri.Query)
                || !string.IsNullOrEmpty(uri.Fragment)
                || !IsLoopbackHost(uri.Host)
                || uri.Port < 0
                || uri.Port > 65535
                || (uri.Port == 0 && !IsIpv4LoopbackHost(uri.Host)))
                throw new InvalidOperationException("The API can listen only on HTTP loopback URLs.");

            ports.Add(uri.Port);
        }

        if (ports.Count == 0)
            throw new InvalidOperationException("At least one HTTP loopback URL is required.");

        return ports.ToArray();
    }

    public static string? GetControlToken(IConfiguration configuration)
    {
        var token = configuration["Cylon:Api:ControlToken"];
        return string.IsNullOrEmpty(token) ? null : token;
    }

    public static string? GetAddressFile(IConfiguration configuration) =>
        string.IsNullOrWhiteSpace(configuration["Cylon:Api:AddressFile"])
            ? null
            : configuration["Cylon:Api:AddressFile"];

    public static string GetDatabasePath(IConfiguration configuration)
    {
        var path = configuration["Cylon:Api:DatabasePath"];
        return string.IsNullOrWhiteSpace(path)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Cylon",
                "work-items.sqlite")
            : path;
    }

    public static string GetRepositoryConfigPath(IConfiguration configuration)
    {
        var path = configuration["Cylon:Api:RepositoryConfigPath"];
        if (string.IsNullOrWhiteSpace(path))
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(GetDatabasePath(configuration)))!, "config.json");
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("The repository configuration path must be absolute.");

        return Path.GetFullPath(path);
    }

    public static LocalActorIds GetActors(IConfiguration configuration)
    {
        var browserActorOverride = configuration["Cylon:Api:BrowserActorId"];
        var browserActorId = browserActorOverride is not null
            ? GetActorId(browserActorOverride, DefaultBrowserActorId)
            : RepositoryLocalActorConfiguration.ReadBrowserActorId(GetRepositoryConfigPath(configuration))
                ?? DefaultBrowserActorId;
        var agentActorId = GetActorId(configuration["Cylon:Api:AgentActorId"], DefaultAgentActorId);
        return new LocalActorIds(new WorkActorId(browserActorId), new WorkActorId(agentActorId));
    }

    public static bool IsLoopbackHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
    }

    private static bool IsIpv4LoopbackHost(string host) =>
        IPAddress.TryParse(host, out var address)
        && address.AddressFamily == AddressFamily.InterNetwork
        && IPAddress.IsLoopback(address);

    private static Guid GetActorId(string? configuredValue, Guid defaultValue)
    {
        if (configuredValue is null)
            return defaultValue;

        if (!Guid.TryParse(configuredValue, out var actorId) || actorId == Guid.Empty)
            throw new InvalidOperationException("Configured local actor IDs must be nonempty GUIDs.");

        return actorId;
    }
}
