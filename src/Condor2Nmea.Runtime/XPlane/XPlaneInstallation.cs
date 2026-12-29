using System.Diagnostics;

namespace Condor2Nmea.Runtime.XPlane;

public static class XPlaneInstallation
{
    /// <summary>True if X-Plane is running on this computer (the program is called "X-Plane" on Windows and macOS).</summary>
    public static bool IsRunning()
    {
        var procs = Process.GetProcessesByName("X-Plane");
        foreach (var p in procs) p.Dispose();
        return procs.Length > 0;
    }
}
