namespace Cylon.Cli;

internal static class Program
{
    public static int Main(string[] args) =>
        Execute(args, Environment.CurrentDirectory, Console.Out, Console.Error);

    internal static int Execute(string[] args, string workingDirectory, TextWriter output, TextWriter error)
    {
        if (args.Length != 1 || args[0] is not ("init" or "start"))
        {
            error.WriteLine("Usage: cylon init|start");
            return 2;
        }

        try
        {
            if (args[0] == "init")
            {
                var databasePath = RepositoryInitializer.Initialize(workingDirectory);
                output.WriteLine($"Cylon database is ready at '{databasePath}'.");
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
    }
}
