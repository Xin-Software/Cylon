using System.Net.Http.Json;
using System.Text.Json;

namespace Cylon.Cli;

internal static class CheckoutCommands
{
    public static void Run(string[] args, string workingDirectory, TextWriter output)
    {
        var commonDirectory = args[1] is "link" or "relink" or "current"
            ? RepositoryInitializer.ResolveCommonDirectory(workingDirectory) : null;
        HostLifecycle.Start();
        var address = HostLifecycle.StartHostApi() ?? throw new ApiStartException("The host API is unavailable.");
        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.Add("Origin", address.TrimEnd('/'));
        using var response = Send(client, args, commonDirectory).GetAwaiter().GetResult();
        var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new ApiStartException($"Checkout API returned HTTP {(int)response.StatusCode}: {body}");
        if (args[1] == "checkouts")
        {
            var list = JsonSerializer.Deserialize<CheckoutList>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new JsonException("Invalid checkout list.");
            foreach (var link in list.Items)
                output.WriteLine($"{link.CommonDirectory}\t{(Directory.Exists(link.CommonDirectory) ? "available" : "unavailable")}");
        }
        else
        {
            var link = JsonSerializer.Deserialize<CheckoutLink>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new JsonException("Invalid checkout link.");
            output.WriteLine($"{link.ProjectId}\t{link.CommonDirectory}");
        }
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string[] args, string? path)
    {
        var attribution = new { kind = "human" };
        return args[1] switch
        {
            "link" => client.PostAsJsonAsync($"/api/projects/{args[2]}/checkouts", new { commonDirectory = path, attribution }),
            "relink" => client.PutAsJsonAsync($"/api/projects/{args[2]}/checkouts", new { oldCommonDirectory = args[3], commonDirectory = path, attribution }),
            "current" => client.GetAsync($"/api/projects/checkouts?commonDirectory={Uri.EscapeDataString(path!)}"),
            _ => client.GetAsync($"/api/projects/{args[2]}/checkouts")
        };
    }

    private sealed record CheckoutList(CheckoutLink[] Items);
    private sealed record CheckoutLink(Guid ProjectId, string CommonDirectory);
}
