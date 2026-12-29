namespace Condor2Nmea.Core.Model;

/// <summary>Origin of a value. Higher priority wins while its value is fresh.</summary>
public enum DataSource
{
    None = 0,
    Spectate = 1,
    Udp = 2,
    Nmea = 3,
    /// <summary>X-Plane 12 (never mixed with the Condor sources).</summary>
    XPlane = 4,
}

public static class DataSourceExtensions
{
    /// <summary>A live value of the own aircraft, not the 1 Hz fallback from Spectate.</summary>
    public static bool IsLive(this DataSource source) => source is DataSource.Nmea or DataSource.Udp or DataSource.XPlane;
}
