using Cylon.Cli;

namespace Cylon.Tests.Cli;

public sealed class WorkListCommandTests
{
    public static TheoryData<string[]> InvalidArguments => new()
    {
        { [] },
        { ["work"] },
        { ["work", "show"] },
        { ["work", "list", "extra"] },
        { ["work", "list", "--status"] },
        { ["work", "list", "--status", ""] },
        { ["work", "list", "--status", "unknown"] },
        { ["work", "list", "--status", "10"] },
        { ["work", "list", "--status", "ready,done"] },
        { ["work", "list", "--kind", "general"] },
        { ["work", "list", "--status", "ready", "--status", "done"] },
        { ["status", "extra"] }
    };

    [Theory]
    [MemberData(nameof(InvalidArguments))]
    public void Execute_WithInvalidArguments_ReportsWorkListUsage(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var result = Program.Execute(arguments, Environment.CurrentDirectory, output, error);

        Assert.Equal(2, result);
        Assert.Empty(output.ToString());
        Assert.Contains("work list [--status <status>]", error.ToString());
    }
}
