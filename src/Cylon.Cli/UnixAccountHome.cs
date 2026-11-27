using System.Runtime.InteropServices;

namespace Cylon.Cli;

internal static class UnixAccountHome
{
    private const string Libc = "libc";
    private const string MacLibc = "/usr/lib/libSystem.B.dylib";
    private const int Interrupted = 4;
    private const int BufferTooSmall = 34;

    public static string Resolve()
    {
        var userId = OperatingSystem.IsMacOS() ? MacEffectiveUserId() : EffectiveUserId();
        for (var size = 1024; size <= 1024 * 1024; size *= 2)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                nint home;
                nint entry;
                int error;
                do
                {
                    error = Lookup(userId, buffer, (nuint)size, out home, out entry);
                } while (error == Interrupted);

                if (error == BufferTooSmall)
                    continue;
                if (error == 0 && entry != 0 && Marshal.PtrToStringUTF8(home) is { } path
                    && Path.IsPathFullyQualified(path))
                    return path;

                break;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        throw new ApiStartException("Cannot resolve the current Unix account's home directory.");
    }

    private static int Lookup(uint userId, nint buffer, nuint size, out nint home, out nint entry)
    {
        if (OperatingSystem.IsLinux())
        {
            var error = LookupLinux(userId, out var account, buffer, size, out entry);
            home = account.Home;
            return error;
        }

        var status = OperatingSystem.IsMacOS()
            ? LookupMac(userId, out var bsdAccount, buffer, size, out entry)
            : LookupFreeBsd(userId, out bsdAccount, buffer, size, out entry);
        home = bsdAccount.Home;
        return status;
    }

    [DllImport(Libc, EntryPoint = "geteuid")]
    private static extern uint EffectiveUserId();

    [DllImport(MacLibc, EntryPoint = "geteuid")]
    private static extern uint MacEffectiveUserId();

    [DllImport(Libc, EntryPoint = "getpwuid_r")]
    private static extern int LookupLinux(uint userId, out LinuxAccount account, nint buffer, nuint size, out nint entry);

    [DllImport(MacLibc, EntryPoint = "getpwuid_r")]
    private static extern int LookupMac(uint userId, out BsdAccount account, nint buffer, nuint size, out nint entry);

    [DllImport(Libc, EntryPoint = "getpwuid_r")]
    private static extern int LookupFreeBsd(uint userId, out BsdAccount account, nint buffer, nuint size, out nint entry);

    // Linux and BSD expose different layouts for the native passwd record.
    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxAccount
    {
        public nint Name;
        public nint Password;
        public uint UserId;
        public uint GroupId;
        public nint Info;
        public nint Home;
        public nint Shell;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BsdAccount
    {
        public nint Name;
        public nint Password;
        public uint UserId;
        public uint GroupId;
        public long ChangedAt;
        public nint Class;
        public nint Info;
        public nint Home;
        public nint Shell;
        public long ExpiresAt;
        public int Fields;
    }
}
