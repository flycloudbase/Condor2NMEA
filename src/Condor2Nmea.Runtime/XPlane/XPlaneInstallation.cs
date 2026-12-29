using System.Diagnostics;

namespace Condor2Nmea.Runtime.XPlane;

public static class XPlaneInstallation
{
    /// <summary>X-Plane's installer lists its folders in %LOCALAPPDATA%\x-plane_install_12.txt.</summary>
    public static bool IsInstalled()
    {
        try
        {
            var list = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "x-plane_install_12.txt");
            return File.Exists(list) && File.ReadLines(list).Any(dir => dir.Trim().Length > 0 && Directory.Exists(dir.Trim()));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>True if X-Plane is running on this computer.</summary>
    public static bool IsRunning()
    {
        var procs = Process.GetProcessesByName("X-Plane");
        foreach (var p in procs) p.Dispose();
        return procs.Length > 0;
    }
}
