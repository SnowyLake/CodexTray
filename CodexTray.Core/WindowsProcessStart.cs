using System.Diagnostics;

namespace CodexTray.Core;

/// <summary>
/// Starts a process without inheriting another concurrent launch's temporary CLI pipe handles.
/// </summary>
public static class WindowsProcessStart
{
    internal static readonly Lock HandleInheritanceLock = new();

    public static Process? Start(ProcessStartInfo startInfo)
    {
        // WHY: .NET enables handle inheritance for direct Windows launches, even when the child has no redirected streams.
        lock (HandleInheritanceLock)
        {
            return Process.Start(startInfo);
        }
    }
}
