namespace Cylon.Cli;

/// <summary>Controls ownership of a host within one user data directory.</summary>
public sealed class HostOwnership : IDisposable
{
    private readonly FileStream _lock;

    private HostOwnership(FileStream ownershipLock, Guid identity)
    {
        _lock = ownershipLock;
        Identity = identity;
    }

    public Guid Identity { get; }

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cylon");

    public static HostOwnership? TryAcquire(string directory)
    {
        Directory.CreateDirectory(directory);
        var ownershipLock = TryOpenLock(directory);
        if (ownershipLock is null)
            return null;

        try
        {
            var identity = Guid.NewGuid();
            File.WriteAllText(Path.Combine(directory, "host-identity"), identity.ToString("D"));
            return new HostOwnership(ownershipLock, identity);
        }
        catch
        {
            ownershipLock.Dispose();
            throw;
        }
    }

    // The returned identity is a discovery hint. The client must verify the host before use.
    public static Guid? Discover(string directory)
    {
        if (!Directory.Exists(directory))
            return null;

        using var availableLock = TryOpenLock(directory);
        if (availableLock is not null)
            return null;

        try
        {
            return Guid.TryParse(File.ReadAllText(Path.Combine(directory, "host-identity")), out var identity)
                ? identity : null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    public void Dispose() => _lock.Dispose();

    private static FileStream? TryOpenLock(string directory)
    {
        try
        {
            return new FileStream(Path.Combine(directory, "host.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) is 11 or 32 or 33)
        {
            return null;
        }
    }
}
