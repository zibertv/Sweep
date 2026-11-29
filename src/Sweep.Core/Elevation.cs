using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace Sweep.Core;

public static class Elevation
{
    /// <summary>True when the current process token is elevated (not merely "user is in Administrators").</summary>
    public static bool IsElevated { get; } = CheckElevated();

    private static bool CheckElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Relaunches the current executable elevated. Returns false if the user declined UAC.</summary>
    public static bool TryRelaunchElevated(string arguments = "")
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception)
        {
            return false; // ERROR_CANCELLED: user clicked "No" on the UAC prompt
        }
    }
}
