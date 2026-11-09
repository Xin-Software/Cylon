using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Cylon.Api;

internal static class ApiProcessLifetime
{
    public static void Detach()
    {
        if (!OperatingSystem.IsLinux() || Setsid() != -1)
            return;

        throw new InvalidOperationException(
            $"The API could not detach from its parent session: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
    }

    [DllImport("libc", EntryPoint = "setsid", SetLastError = true)]
    private static extern int Setsid();
}
