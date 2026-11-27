using Cylon.Cli;

using var ownership = HostOwnership.TryAcquire(args[0]);
if (ownership is null)
    return 1;
Console.WriteLine(ownership.Identity);
Console.Out.Flush();
Console.ReadLine();
return 0;
