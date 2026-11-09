namespace Cylon.Cli;

internal static class Program
{
    public static int Main(string[] args) =>
        Execute(args, Environment.CurrentDirectory, Console.Out, Console.Error);

    internal static int Execute(string[] args, string workingDirectory, TextWriter output, TextWriter error)
    {
        if (args.Length != 1 || args[0] != "init")
        {
            error.WriteLine("Usage: cylon init");
            return 2;
        }

        try
        {
            var databasePath = RepositoryInitializer.Initialize(workingDirectory);
            output.WriteLine($"Cylon database is ready at '{databasePath}'.");
            return 0;
        }
        catch (InitializationException exception)
        {
            error.WriteLine(exception.Message);
            return 1;
        }
    }
}
