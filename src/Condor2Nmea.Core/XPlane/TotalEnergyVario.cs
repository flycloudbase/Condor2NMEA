namespace Condor2Nmea.Core.XPlane;

/// <summary>
/// Total energy compensated vario: climb rate plus the change of kinetic energy per weight, d/dt (h + V²/2g).
/// X-Plane has a dataref for this, but it was wrong by about a factor of two before 12.05, so it is computed here.
/// Both parts pass the same low-pass filter, therefore a pull-up without lift really shows zero.
/// </summary>
public sealed class TotalEnergyVario
{
    private const double Gravity = 9.80665;
    private DateTime _last;
    private double _energyHeight;
    private double _climb;

    /// <summary>Response time [s], similar to a fast electronic vario.</summary>
    public double TimeConstant { get; init; } = 0.8;

    /// <param name="now">Time of the sample.</param>
    /// <param name="trueAirspeed">[m/s]</param>
    /// <param name="climbRate">[m/s]</param>
    public double Update(DateTime now, double trueAirspeed, double climbRate)
    {
        var energyHeight = trueAirspeed * trueAirspeed / (2 * Gravity);
        var dt = (now - _last).TotalSeconds;
        _last = now;
        // first sample, pause or a new flight: start over instead of reporting a jump
        if (dt is <= 0 or > 2 || Math.Abs(energyHeight - _energyHeight) > 150)
        {
            _energyHeight = energyHeight;
            _climb = climbRate;
            return climbRate;
        }
        var share = 1 - Math.Exp(-dt / TimeConstant);
        var step = (energyHeight - _energyHeight) * share;
        _energyHeight += step;
        _climb += (climbRate - _climb) * share;
        return _climb + step / dt;
    }
}
