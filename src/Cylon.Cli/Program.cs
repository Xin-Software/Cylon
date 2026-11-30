using System.Text.Json;
using System.Net.Http.Json;

namespace Cylon.Cli;

internal static class Program
{
    public static int Main(string[] args) =>
        Execute(args, Environment.CurrentDirectory, Console.Out, Console.Error);

    internal static int Execute(string[] args, string workingDirectory, TextWriter output, TextWriter error)
    {
        if (args is ["--collector-run", var collectorExecutable, var collectorConfig])
            return TelemetryStorageService.RunWindowsCollector(collectorExecutable, collectorConfig).GetAwaiter().GetResult();
        if (args is ["--host-process", var launchPermit] && Guid.TryParse(launchPermit, out var permit))
            return HostLifecycle.RunAsync(permit).GetAwaiter().GetResult();
        if (args is ["knowledge", "migrate" or "verify" or "cutover"] or ["knowledge", "backup", _])
            return KnowledgeMigrationCommand.Run(workingDirectory, args, output, error);
        if (args is ["knowledge", "hook", "pre-commit" or "post-commit" or "post-merge"]
            || args is ["knowledge", "resolve", _, ..])
            return KnowledgeHooks.Run(args, workingDirectory, output, error);

        var isProjectCommand = args is ["project", "list" or "unregister"];
        var isCheckoutCommand = args is ["project", "current"]
            || args.Length == 3 && args[0] == "project" && args[1] is "link" or "checkouts" && Guid.TryParse(args[2], out _)
            || args.Length == 4 && args[0] == "project" && args[1] == "relink" && Guid.TryParse(args[2], out _);
        var isCheckout = args is ["project", "checkout"];
        var isStorageService = args is ["service", "stop" or "restart", "telemetry-storage"];
        var isWriterService = args is ["service", "stop" or "restart", "telemetry-writer"];
        var isCollectorService = args is ["service", "stop" or "restart", "collector"];
        var isService = isStorageService || isWriterService || isCollectorService || args is ["service", "stop" or "restart", "api"]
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
            error.WriteLine("       cylon service stop|restart telemetry-storage|telemetry-writer|collector");
            error.WriteLine("       cylon project list|unregister|checkout|current|link <project-id>|checkouts <project-id>|relink <project-id> <old-common-directory>");
            error.WriteLine("       cylon work list [--status <status>]");
            error.WriteLine("       cylon knowledge migrate|verify|cutover");
            error.WriteLine("       cylon knowledge backup <new-file>");
            error.WriteLine("       cylon knowledge resolve <chosen-leaf> [other-leaf...]");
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
                    : isWriterService ? HostLifecycle.ControlWriter(args[1])
                    : isCollectorService ? HostLifecycle.ControlCollector(args[1])
                    : HostLifecycle.ControlApi(null, args[1]));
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

            if (args[0] == "start")
            {
                output.WriteLine(HostLifecycle.Start());
                if (HostLifecycle.StartHostApi() is { } address)
                    output.WriteLine($"Cylon API is ready at '{address}'.");
            }
            else if (args[0] == "status")
            {
                var hostStatus = HostLifecycle.Status();
                output.WriteLine(hostStatus);
                if (hostStatus == "Cylon host is running.")
                {
                    if (HostLifecycle.HostApiStatus() is { } apiStatus) output.WriteLine(apiStatus);
                    if (HostLifecycle.TelemetryStatus() is { } telemetryStatus) output.WriteLine(telemetryStatus);
                }
            }
            else
            {
                output.WriteLine(HostLifecycle.Stop());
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

}
