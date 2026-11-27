using System.Net.Http.Json;
using System.Text.Json;

namespace Cylon.Cli;

internal static class ProjectCommands
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Run(string command, string workingDirectory, TextWriter output)
    {
        var root = command == "init" ? RepositoryInitializer.ResolveCurrentRoot(workingDirectory) : null;
        var path = command is "init" or "unregister" ? RepositoryInitializer.ResolveCommonDirectory(workingDirectory) : null;
        var branch = command == "init" ? KnowledgeSyncClient.CurrentBranch(root!) : null;
        HostLifecycle.Start();
        var address = HostLifecycle.StartHostApi() ?? throw new ApiStartException("The host API is unavailable.");
        using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.Add("Origin", address.TrimEnd('/'));
        var attribution = new { kind = "human" };
        if (command == "init")
        {
            var project = Read<Project>(client.PostAsJsonAsync("/api/projects/register-checkout", new
            {
                name = Path.GetFileName(root), commonDirectory = path, attribution
            }).GetAwaiter().GetResult());
            client.DefaultRequestHeaders.Add("X-Cylon-Project", project.Id.ToString("D"));
            Read<Workspace>(client.PostAsJsonAsync("/api/workspaces", new { branch, attribution }).GetAwaiter().GetResult());
            output.WriteLine($"{project.Id}\t{project.Name}\t{project.Slug}");
        }
        else if (command == "unregister")
        {
            var link = Read<CheckoutLink>(client.GetAsync($"/api/projects/checkouts?commonDirectory={Uri.EscapeDataString(path!)}").GetAwaiter().GetResult());
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/projects/{link.ProjectId}") { Content = JsonContent.Create(new { attribution }) };
            using var response = client.Send(request);
            EnsureSuccess(response);
            output.WriteLine($"Unregistered project {link.ProjectId}.");
        }
        else
        {
            var projects = Read<ProjectList>(client.GetAsync("/api/projects").GetAwaiter().GetResult());
            foreach (var project in projects.Items)
            {
                output.WriteLine($"{project.Id}\t{project.Name}\t{project.Slug}");
                var links = Read<CheckoutList>(client.GetAsync($"/api/projects/{project.Id}/checkouts").GetAwaiter().GetResult());
                foreach (var link in links.Items)
                    output.WriteLine($"  {link.CommonDirectory}\t{(Directory.Exists(link.CommonDirectory) ? "available" : "unavailable")}");
            }
        }
    }

    private static T Read<T>(HttpResponseMessage response)
    {
        using (response)
        {
            EnsureSuccess(response);
            return JsonSerializer.Deserialize<T>(response.Content.ReadAsStringAsync().GetAwaiter().GetResult(), JsonOptions)
                ?? throw new JsonException("Invalid project API response.");
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new ApiStartException($"Project API returned HTTP {(int)response.StatusCode}: {response.Content.ReadAsStringAsync().GetAwaiter().GetResult()}");
    }

    private sealed record Workspace(Guid Id, string Branch);
    private sealed record Project(Guid Id, string Name, string Slug);
    private sealed record ProjectList(Project[] Items);
    private sealed record CheckoutLink(Guid ProjectId, string CommonDirectory);
    private sealed record CheckoutList(CheckoutLink[] Items);
}
