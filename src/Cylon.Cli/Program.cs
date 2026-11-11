using System.Text.Json;

namespace Cylon.Cli;

internal static class Program
{
    public static int Main(string[] args) =>
        Execute(args, Environment.CurrentDirectory, Console.Out, Console.Error);

    internal static int Execute(string[] args, string workingDirectory, TextWriter output, TextWriter error)
    {
        var isWorkList = args.Length is 2 or 4 && args[0] == "work" && args[1] == "list"
            && (args.Length == 2 || args[2] == "--status" && WorkItemLister.IsValidStatus(args[3]));
        if (!isWorkList && (args.Length != 1 || args[0] is not ("init" or "start" or "status" or "stop")))
        {
            error.WriteLine("Usage: cylon init|start|status|stop");
            error.WriteLine("       cylon work list [--status <status>]");
            error.WriteLine("Statuses: backlog, ready, inProgress, blocked, awaitingReview, rejected, done, cancelled");
            return 2;
        }

        try
        {
            if (isWorkList)
            {
                var workAddress = ApiStarter.Status(workingDirectory);
                if (workAddress is null)
                {
                    error.WriteLine("Cylon API is not running. Run 'cylon start' first.");
                    return 1;
                }

                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                var status = args.Length == 4 ? args[3] : null;
                output.Write(WorkItemLister.ListAsync(client, workAddress, status).GetAwaiter().GetResult());
                return 0;
            }

            if (args[0] == "init")
            {
                var databasePath = RepositoryInitializer.Initialize(workingDirectory);
                output.WriteLine($"Cylon database is ready at '{databasePath}'.");
                output.WriteLine(
                    $"Default Human actor ID: {Cylon.Application.WorkActors.EnsureDefaultHumanHandler.DefaultHumanActorId}");
                return 0;
            }

            if (args[0] == "status")
            {
                var statusAddress = ApiStarter.Status(workingDirectory);
                output.WriteLine(statusAddress is null
                    ? "Cylon repository is initialized; API is not running."
                    : $"Cylon repository is initialized; API is running at '{statusAddress}'.");
                return 0;
            }

            if (args[0] == "stop")
            {
                var wasRunning = ApiStarter.Stop(workingDirectory);
                output.WriteLine(wasRunning
                    ? "Cylon API stopped."
                    : "Cylon repository is initialized; API is not running.");
                return 0;
            }

            var address = ApiStarter.Start(workingDirectory);
            output.WriteLine($"Cylon API is ready at '{address}'.");
            return 0;
        }
        catch (Exception exception) when (exception is InitializationException or ApiStartException)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            error.WriteLine($"Could not list work items: {exception.Message}");
            return 1;
        }
    }
}
