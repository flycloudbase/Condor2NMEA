namespace Condor2Nmea.Core.Config;

/// <summary>
/// Which of the two programs is running. Condor2NMEA (Condor 3, Windows) and Xplane2nmea (X-Plane 12, Windows and macOS)
/// share this code, but keep their own settings, firewall rule and name in the data they send.
/// </summary>
public static class Product
{
    public const string Condor2Nmea = "Condor2NMEA";
    public const string Xplane2nmea = "Xplane2nmea";

    /// <summary>Set once at the very start of the program.</summary>
    public static string Name { get; set; } = Condor2Nmea;
}
