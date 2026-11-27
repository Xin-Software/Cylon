namespace Cylon.Cli;

/// <summary>Controls ownership of a host within one user data directory.</summary>
public sealed class HostOwnership : IDisposable
{
    internal const string EndpointFileName = "host-endpoint";

    private readonly FileStream _lock;

    private HostOwnership(FileStream ownershipLock, Guid identity)
    {
        _lock = ownershipLock;
        Identity = identity;
    }

    public Guid Identity { get; }

    private static readonly Lazy<string> AccountDirectory = new(ResolveAccountDirectory);

    public static string DefaultDirectory => AccountDirectory.Value;

    private static string ResolveAccountDirectory()
    {
        var profile = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()
            ? UnixAccountHome.Resolve()
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(profile))
            throw new ApiStartException("Cannot resolve the current account's home directory.");
        return Path.Combine(profile, ".cylon");
    }

    public static HostOwnership? TryAcquire(string directory)
    {
        Directory.CreateDirectory(directory);
        var ownershipLock = TryOpenLock(Path.Combine(directory, "host.lock"));
        if (ownershipLock is null)
            return null;

        try
        {
            // A new credential must never be paired with a previous owner's endpoint.
            File.Delete(Path.Combine(directory, EndpointFileName));
            var identity = Guid.NewGuid();
            PublishIdentity(directory, identity);
            return new HostOwnership(ownershipLock, identity);
        }
        catch
        {
            ownershipLock.Dispose();
            throw;
        }
    }

    // The returned identity is a discovery hint. The client must verify the host before use.
    public static Guid? Discover(string directory) => DiscoverState(directory).Identity;

    internal static (bool IsHeld, Guid? Identity) DiscoverState(string directory)
    {
        if (!Directory.Exists(directory))
            return (false, null);

        using var availableLock = TryOpenLock(Path.Combine(directory, "host.lock"));
        if (availableLock is not null)
            return (false, null);

        try
        {
            var hasIdentity = Guid.TryParse(File.ReadAllText(Path.Combine(directory, "host-identity")), out var identity);
            return (true, hasIdentity ? identity : null);
        }
        catch (FileNotFoundException)
        {
            return (true, null);
        }
    }

    private static void PublishIdentity(string directory, Guid identity)
    {
        var path = Path.Combine(directory, "host-identity");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, identity.ToString("D"));
            return;
        }

        // A previous host may have left a file with broader permissions.
        File.Delete(path);
        using var writer = new StreamWriter(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        writer.Write(identity.ToString("D"));
    }

    public void Dispose() => _lock.Dispose();

    internal static FileStream? TryOpenLock(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) is 11 or 32 or 33)
        {
            return null;
        }
    }
}
