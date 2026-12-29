namespace Condor2Nmea.Core.XPlane;

/// <summary>A subscription: X-Plane sends the value of <paramref name="Path"/> marked with <paramref name="Index"/>.</summary>
public readonly record struct XPlaneDataref(int Index, string Path, int Frequency);

/// <summary>
/// The X-Plane 12 datarefs the bridge reads. Names and units checked against https://developer.x-plane.com/datarefs/.
/// </summary>
public static class XPlaneDatarefs
{
    /// <summary>Rate of the flight data [Hz].</summary>
    public const int FlightHz = 10;
    /// <summary>Rate of the traffic positions [Hz].</summary>
    public const int TrafficHz = 4;

    // --- own aircraft, FlightHz
    public const string Latitude = "sim/flightmodel/position/latitude";                   // deg
    public const string Longitude = "sim/flightmodel/position/longitude";                 // deg
    public const string Elevation = "sim/flightmodel/position/elevation";                 // m MSL
    public const string HeightAboveGround = "sim/flightmodel/position/y_agl";             // m
    public const string VelocityX = "sim/flightmodel/position/local_vx";                  // m/s, OpenGL: +x = east
    public const string VelocityZ = "sim/flightmodel/position/local_vz";                  // m/s, OpenGL: +z = south
    public const string LocalHeading = "sim/flightmodel/position/psi";                    // deg, relative to the OpenGL axes
    public const string TrueHeading = "sim/flightmodel/position/true_psi";                // deg true
    public const string ClimbRate = "sim/flightmodel/position/vh_ind";                    // m/s
    public const string TrueAirspeed = "sim/flightmodel/position/true_airspeed";          // m/s
    public const string IndicatedAirspeed = "sim/flightmodel/position/indicated_airspeed"; // kt
    public const string Pitch = "sim/flightmodel/position/theta";                         // deg, + nose up
    public const string Roll = "sim/flightmodel/position/phi";                            // deg, + right wing down
    public const string RollRate = "sim/flightmodel/position/P";                          // deg/s
    public const string PitchRate = "sim/flightmodel/position/Q";                         // deg/s
    public const string YawRate = "sim/flightmodel/position/R";                           // deg/s
    public const string GLoad = "sim/flightmodel/forces/g_nrml";                          // g, 1 in level flight
    public const string OnGround = "sim/flightmodel/failures/onground_any";               // 0/1
    public const string FlapHandle = "sim/cockpit2/controls/flap_handle_request_ratio";     // 0 = first notch, 1 = last notch
    public const string WindDirection = "sim/weather/aircraft/wind_now_direction_degt";   // deg true, blowing FROM
    public const string WindSpeed = "sim/weather/aircraft/wind_now_speed_msc";            // m/s
    public const string WindVertical = "sim/weather/aircraft/wind_now_y_msc";             // m/s, OpenGL: +y = up

    // --- own aircraft, 1 Hz
    public const string ZuluTime = "sim/time/zulu_time_sec";                              // s since midnight UTC
    public const string LocalTime = "sim/time/local_time_sec";                            // s since local midnight
    public const string LocalDate = "sim/time/local_date_days";                           // days since 1 January
    public const string Jettison = "sim/flightmodel/weight/m_jettison";                   // kg, water ballast in gliders
    public const string Com1 = "sim/cockpit2/radios/actuators/com1_frequency_hz_833";     // kHz, e.g. 122805
    public const string HasFlaps = "sim/aircraft/parts/acf_flapEQ";                        // 0/1
    public const string FlapDetents = "sim/aircraft/controls/acf_flap_detents";           // notches without the first ("zeroth") one
    public const string Registration = "sim/aircraft/view/acf_tailnum";                   // text
    public const string AircraftName = "sim/aircraft/view/acf_ui_name";                   // text
    public const int RegistrationLength = 12;
    public const int AircraftNameLength = 20;

    // --- other aircraft: AI, LiveTraffic, xPilot, …; slot 0 is the own aircraft
    public const string TargetPrefix = "sim/cockpit2/tcas/targets/";
    public const string TargetCount = "sim/cockpit2/tcas/indicators/tcas_num_acf";
    public const string TargetId = TargetPrefix + "modeS_id";
    public const string TargetCallsign = TargetPrefix + "flight_id";                      // text, 8 characters per slot
    public const string TargetLatitude = TargetPrefix + "position/lat";                   // deg
    public const string TargetLongitude = TargetPrefix + "position/lon";                  // deg
    public const string TargetElevation = TargetPrefix + "position/ele";                  // m MSL
    public const string TargetClimbRate = TargetPrefix + "position/vertical_speed";       // ft/min
    public const string TargetSpeed = TargetPrefix + "position/V_msc";                    // m/s, length of the velocity vector
    public const string TargetTrack = TargetPrefix + "position/hpath";                    // deg true
    public const int TargetSlots = 64;
    public const int CallsignLength = 8;

    private const int TargetIdIndex = 500;
    private const int TargetCountIndex = 499;
    private const int TargetDetailIndex = 1000;
    private const int DetailsPerTarget = 16;

    private static readonly string[] FlightPaths =
    {
        Latitude, Longitude, Elevation, HeightAboveGround, VelocityX, VelocityZ, LocalHeading, TrueHeading, ClimbRate, TrueAirspeed,
        IndicatedAirspeed, Pitch, Roll, RollRate, PitchRate, YawRate, GLoad, OnGround, FlapHandle, WindDirection, WindSpeed, WindVertical,
    };

    private static readonly string[] SlowPaths = { ZuluTime, LocalTime, LocalDate, Jettison, Com1, HasFlaps, FlapDetents };

    private static readonly string[] TargetPaths =
        { TargetLatitude, TargetLongitude, TargetElevation, TargetClimbRate, TargetSpeed, TargetTrack };

    /// <summary>Everything about the own aircraft.</summary>
    public static IReadOnlyList<XPlaneDataref> OwnAircraft { get; } = FlightPaths.Select(p => (Path: p, Hz: FlightHz))
        .Concat(SlowPaths.Select(p => (Path: p, Hz: 1)))
        // text datarefs are byte arrays, X-Plane sends them one character at a time
        .Concat(Enumerable.Range(0, RegistrationLength).Select(i => (Path: $"{Registration}[{i}]", Hz: 1)))
        .Concat(Enumerable.Range(0, AircraftNameLength).Select(i => (Path: $"{AircraftName}[{i}]", Hz: 1)))
        .Select((x, i) => new XPlaneDataref(i, x.Path, x.Hz)).ToList();

    /// <summary>
    /// Which target slots are in use: their ids and the number of aircraft. Plugins may leave gaps between the slots,
    /// so the number alone is not enough.
    /// </summary>
    public static IReadOnlyList<XPlaneDataref> TargetOverview { get; } = Enumerable.Range(1, TargetSlots - 1)
        .Select(slot => new XPlaneDataref(TargetIdIndex + slot, $"{TargetId}[{slot}]", 1))
        .Prepend(new XPlaneDataref(TargetCountIndex, TargetCount, 1)).ToList();

    /// <summary>Position, movement and callsign of one target.</summary>
    public static IEnumerable<XPlaneDataref> TargetDetails(int slot)
    {
        var index = TargetDetailIndex + slot * DetailsPerTarget;
        foreach (var path in TargetPaths)
            yield return new XPlaneDataref(index++, $"{path}[{slot}]", TrafficHz);
        // the last character always is the terminating zero
        for (var i = 0; i < CallsignLength - 1; i++)
            yield return new XPlaneDataref(index++, $"{TargetCallsign}[{slot * CallsignLength + i}]", 1);
    }

    /// <summary>Splits "name[12]" into name and 12; -1 without index.</summary>
    public static (string Name, int Element) SplitElement(string path)
    {
        var open = path.EndsWith(']') ? path.LastIndexOf('[') : -1;
        return open > 0 && int.TryParse(path.AsSpan(open + 1, path.Length - open - 2), out var n) ? (path[..open], n) : (path, -1);
    }
}
