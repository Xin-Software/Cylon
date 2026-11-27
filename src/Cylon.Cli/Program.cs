using System.Text.Json;
using System.Net.Http.Json;

namespace Cylon.Cli;

internal static class Program
{
    public static int Main(string[] args) =>
        Execute(args, Environment.CurrentDirectory, Console.Out, Console.Error);

    internal static int Execute(string[] args, string workingDirectory, TextWriter output, TextWriter error)
    {
        if (args is ["--host-process", var launchPermit] && Guid.TryParse(launchPermit, out var permit))
            return HostLifecycle.RunAsync(permit).GetAwaiter().GetResult();
        if (args is ["knowledge", "migrate" or "verify" or "cutover"] or ["knowledge", "backup", _])
            return KnowledgeMigrationCommand.Run(workingDirectory, args, output, error);
        if (args is ["knowledge", "hook", "pre-commit" or "post-commit" or "post-merge"]
            || args is ["knowledge", "resolve", _, _, ..])
            return KnowledgeHooks.Run(args, workingDirectory, output, error);

        var isProjectCommand = args is ["project", "list" or "unregister"];
        var isCheckoutCommand = args is ["project", "current"]
            || args.Length == 3 && args[0] == "project" && args[1] is "link" or "checkouts" && Guid.TryParse(args[2], out _)
            || args.Length == 4 && args[0] == "project" && args[1] == "relink" && Guid.TryParse(args[2], out _);
        var isCheckout = args is ["project", "checkout"];
        var isStorageService = args is ["service", "stop" or "restart", "telemetry-storage"];
        var isService = isStorageService || args is ["service", "stop" or "restart", "api"]
            or ["service", "stop" or "restart", "api", "--host"];
        var hostOnly = args is ["start" or "status", "--host"]
            or ["service", "stop" or "restart", "api", "--host"];
        var withExtraSkills = args is ["init", "--with-extra-skills"];
        var isInit = args is ["init"] || withExtraSkills;
        var isWorkList = args.Length is 2 or 4 && args[0] == "work" && args[1] == "list"
            && (args.Length == 2 || args[2] == "--status" && WorkItemLister.IsValidStatus(args[3]));
        if (!isInit && !isWorkList && !isCheckout && !isCheckoutCommand && !isProjectCommand && !isService && !hostOnly && (args.Length != 1 || args[0] is not ("start" or "status" or "stop" or "workspace")))
        {
            error.WriteLine("Usage: cylon init [--with-extra-skills]");
            error.WriteLine("       cylon start|status|stop|workspace");
            error.WriteLine("       cylon start|status --host");
            error.WriteLine("       cylon service stop|restart api [--host]");
            error.WriteLine("       cylon service stop|restart telemetry-storage");
            error.WriteLine("       cylon project list|unregister|checkout|current|link <project-id>|checkouts <project-id>|relink <project-id> <old-common-directory>");
            error.WriteLine("       cylon work list [--status <status>]");
            error.WriteLine("       cylon knowledge migrate|verify|cutover");
            error.WriteLine("       cylon knowledge backup <new-file>");
            error.WriteLine("       cylon knowledge resolve <chosen-leaf> <other-leaf>...");
            error.WriteLine("Statuses: backlog, ready, inProgress, blocked, awaitingReview, rejected, done, cancelled");
            return 2;
        }

        try
        {
            if (isProjectCommand)
            {
                ProjectCommands.Run(args[1], workingDirectory, output);
                return 0;
            }

            if (isCheckoutCommand)
            {
                CheckoutCommands.Run(args, workingDirectory, output);
                return 0;
            }

            if (isCheckout)
            {
                output.WriteLine(RepositoryInitializer.ResolveCommonDirectory(workingDirectory));
                return 0;
            }

            if (isService)
            {
                output.WriteLine(isStorageService
                    ? HostLifecycle.ControlTelemetryStorage(args[1])
                    : HostLifecycle.ControlApi(!hostOnly && InRepository(workingDirectory) ? workingDirectory : null, args[1]));
                return 0;
            }

            if (args is ["workspace"])
            {
                output.WriteLine(KnowledgeSyncClient.Synchronize(workingDirectory, error));
                return 0;
            }

            if (isWorkList)
            {
                var commonDirectory = RepositoryInitializer.ResolveCommonDirectory(workingDirectory);
                HostLifecycle.Start();
                var workAddress = HostLifecycle.StartHostApi()
                    ?? throw new ApiStartException("The host API is unavailable.");
                using var client = new HttpClient { BaseAddress = new Uri(workAddress), Timeout = TimeSpan.FromSeconds(10) };
                using var lookup = client.GetAsync($"/api/projects/checkouts?commonDirectory={Uri.EscapeDataString(commonDirectory)}").GetAwaiter().GetResult();
                if (lookup.IsSuccessStatusCode)
                {
                    var link = lookup.Content.ReadFromJsonAsync<CheckoutProject>().GetAwaiter().GetResult()
                        ?? throw new JsonException("Invalid checkout link.");
                    if (link.ProjectId == Guid.Empty) throw new JsonException("Invalid project ID.");
                    client.DefaultRequestHeaders.Add("X-Cylon-Project", link.ProjectId.ToString("D"));
                }
                else
                {
                    throw new ApiStartException($"Checkout API returned HTTP {(int)lookup.StatusCode}: {lookup.Content.ReadAsStringAsync().GetAwaiter().GetResult()}");
                }
                var status = args.Length == 4 ? args[3] : null;
                output.Write(WorkItemLister.ListAsync(client, workAddress, status).GetAwaiter().GetResult());
                return 0;
            }

            if (isInit)
            {
                var root = RepositoryInitializer.ResolveCurrentRoot(workingDirectory);
                using var setupLock = SkillInstaller.LockWorktree(root);
                ProjectCommands.Run("init", workingDirectory, output);
                KnowledgeHooks.Install(workingDirectory);
                output.WriteLine($"Knowledge workspace is ready: {KnowledgeSyncClient.Synchronize(workingDirectory, error)}.");
                SkillInstaller.Install(root, workingDirectory, withExtraSkills, output);
                return 0;
            }

            // Host commands also work when Git is unavailable or no checkout exists.
            var inRepository = !hostOnly && InRepository(workingDirectory);

            if (args[0] == "start")
            {
                var hostStatus = HostLifecycle.Start();
                if (inRepository)
                    output.WriteLine($"Cylon API is ready at '{HostLifecycle.StartApi(workingDirectory)}'.");
                else
                {
                    output.WriteLine(hostStatus);
                    if (HostLifecycle.StartHostApi() is { } address)
                        output.WriteLine($"Cylon API is ready at '{address}'.");
                }
            }
            else if (args[0] == "status")
            {
                var hostStatus = HostLifecycle.Status();
                output.WriteLine(hostStatus);
                if (!inRepository && hostStatus == "Cylon host is running." && HostLifecycle.HostApiStatus() is { } apiStatus)
                    output.WriteLine(apiStatus);
                if (inRepository && File.Exists(RepositoryInitializer.ResolveDatabasePath(workingDirectory)))
                {
                    var failureStatus = hostStatus == "Cylon host is running."
                        ? HostLifecycle.ApiFailureStatus(workingDirectory) : null;
                    if (failureStatus is not null) output.WriteLine(failureStatus);
                    var address = ApiStarter.Status(workingDirectory);
                    output.WriteLine(address is null
                        ? failureStatus?.StartsWith("API is stopped.\n", StringComparison.Ordinal) == true
                            ? "Cylon repository is initialized; no API instance is registered."
                            : failureStatus?.StartsWith("API most recent failure:", StringComparison.Ordinal) == true
                                ? "Cylon API is unavailable; no API instance is registered."
                                : "Cylon repository is initialized; no API instance is registered."
                        : $"Cylon repository is initialized; API is running at '{address}'.");
                }
                if (hostStatus == "Cylon host is running." && HostLifecycle.TelemetryStatus() is { } telemetryStatus)
                    output.WriteLine(telemetryStatus);
            }
            else
            {
                var hostStatus = HostLifecycle.Stop();
                if (inRepository && File.Exists(RepositoryInitializer.ResolveDatabasePath(workingDirectory)))
                    output.WriteLine(ApiStarter.Stop(workingDirectory) ? "Cylon API stopped."
                        : "Cylon repository is initialized; API is not running.");
                output.WriteLine(hostStatus);
            }
            return 0;
        }
        catch (Exception exception) when (exception is InitializationException or ApiStartException or Cylon.Infrastructure.Knowledge.WorkspaceBranchException)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            error.WriteLine($"Could not complete the command: {exception.Message}");
            return 1;
        }
    }

    private sealed record CheckoutProject(Guid ProjectId);

    private static bool InRepository(string workingDirectory)
    {
        try
        {
            RepositoryInitializer.ResolveCurrentRoot(workingDirectory);
            return true;
        }
        catch (InitializationException) { return false; }
    }
}
