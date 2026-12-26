using System.Runtime.InteropServices;

namespace Packboat.Cli;

internal static class NewFiles
{
    /// <summary>
    /// Makes new files readable for everyone and writable for root only, unless they ask for less. Servers differ in this. Without it, the services
    /// can't read their settings on a strict server, and SSH refuses its own settings on a loose one.
    /// </summary>
    public static void UseNormalPermissions()
    {
        if (!OperatingSystem.IsWindows()) _ = Umask(Convert.ToUInt32("022", 8));
    }

    [DllImport("libc", EntryPoint = "umask")] private static extern uint Umask(uint mask);
}
