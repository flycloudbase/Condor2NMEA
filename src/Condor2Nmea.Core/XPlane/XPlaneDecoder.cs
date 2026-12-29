using System.Text;
using Condor2Nmea.Core.Geo;
using Condor2Nmea.Core.Model;
using Condor2Nmea.Core.Nmea;
using Condor2Nmea.Core.Parsing;

namespace Condor2Nmea.Core.XPlane;

/// <summary>
/// Turns X-Plane dataref values ("dataref=value" lines) into <see cref="FlightState"/> values and traffic. A packet
/// only contains some of the datarefs, so the latest value of each is kept. Thread-safe.
/// </summary>
public sealed class XPlaneDecoder
{
    private const double KnotsToMs = 0.514444;
    private const double FeetPerMinuteToMs = 0.00508;
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(5);

    private readonly object _lock = new();
    private readonly Dictionary<string, double> _values = new(StringComparer.Ordinal);
    private readonly char?[] _registration = new char?[XPlaneDatarefs.RegistrationLength];
    private readonly char?[] _aircraftName = new char?[XPlaneDatarefs.AircraftNameLength];
    private readonly Target?[] _targets = new Target?[XPlaneDatarefs.TargetSlots];
    private TotalEnergyVario _vario = new();
    private DateTime _lastPacket;
    private bool _hadBallast;
    private bool _trafficChanged;

    /// <summary>
    /// Report the vertical wind at the aircraft as netto. Off by default: X-Plane does not document whether this value
    /// contains the thermals.
    /// </summary>
    public bool NettoFromVerticalWind { get; set; }

    private sealed class Target
    {
        public uint Id;
        public double? Latitude, Longitude, Elevation, ClimbRate, Speed, Track;
        public DateTime PositionTime;
        public readonly char?[] Callsign = new char?[XPlaneDatarefs.CallsignLength];
    }

    /// <summary>Applies a block of lines. Returns true if it contained data of the own aircraft.</summary>
    public bool Apply(string text, FlightState state, DateTime now)
    {
        lock (_lock)
        {
            if (now - _lastPacket > MaxGap)
                Reset(); // X-Plane was restarted or a new flight loaded
            _lastPacket = now;

            bool own = false, airspeed = false;
            foreach (var line in text.Split('\n'))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0 || !Inv.TryDouble(line[(eq + 1)..], out var v))
                    continue;
                var (name, element) = XPlaneDatarefs.SplitElement(line[..eq].Trim());
                if (name == XPlaneDatarefs.TargetCount)
                {
                    _values[name] = v;
                    _trafficChanged = true;
                }
                else if (element < 0)
                {
                    _values[name] = v;
                    own = true;
                    airspeed |= name == XPlaneDatarefs.TrueAirspeed;
                }
                else if (name == XPlaneDatarefs.Registration)
                    SetCharacter(_registration, element, v);
                else if (name == XPlaneDatarefs.AircraftName)
                    SetCharacter(_aircraftName, element, v);
                else if (name.StartsWith(XPlaneDatarefs.TargetPrefix, StringComparison.Ordinal))
                    ApplyTarget(name, element, v, now);
            }
            if (own)
                state.Update(s => ApplyOwn(s, now, airspeed));
            return own;
        }
    }

    private void Reset()
    {
        _values.Clear();
        Array.Clear(_registration);
        Array.Clear(_aircraftName);
        Array.Clear(_targets);
        _vario = new TotalEnergyVario();
        _hadBallast = false;
    }

    private double? Get(string name) => _values.TryGetValue(name, out var v) ? v : null;

    private void ApplyOwn(FlightState s, DateTime now, bool airspeedUpdated)
    {
        const DataSource src = DataSource.XPlane;
        void Set(Field<double> field, double? value)
        {
            if (value is { } v) s.Set(field, v, now, src);
        }

        if (Get(XPlaneDatarefs.Latitude) is { } lat && Get(XPlaneDatarefs.Longitude) is { } lon)
        {
            var p = new GeoPoint(lat, lon);
            if (p.IsValid && !(lat == 0 && lon == 0))
                s.Set(s.Position, p, now, src);
        }
        // Condor's "barometric" altitude in LXWP0 is the true altitude above sea level as well
        Set(s.GpsAltitude, Get(XPlaneDatarefs.Elevation));
        Set(s.BaroAltitude, Get(XPlaneDatarefs.Elevation));

        var heading = Get(XPlaneDatarefs.TrueHeading);
        if (Get(XPlaneDatarefs.VelocityX) is { } vx && Get(XPlaneDatarefs.VelocityZ) is { } vz)
        {
            var speed = Math.Sqrt(vx * vx + vz * vz);
            Set(s.GroundSpeed, speed);
            // X-Plane's axes only point exactly north at one place; the two headings tell the difference here
            var convergence = heading - Get(XPlaneDatarefs.LocalHeading) ?? 0;
            Set(s.Track, speed > 0.5
                ? GeoMath.NormalizeDegrees(GeoMath.ToDegrees(Math.Atan2(vx, -vz)) + convergence)
                : heading is { } h ? GeoMath.NormalizeDegrees(h) : null);
        }
        if (heading is { } hd)
            Set(s.Heading, GeoMath.NormalizeDegrees(hd));

        var tas = Get(XPlaneDatarefs.TrueAirspeed);
        var climb = Get(XPlaneDatarefs.ClimbRate);
        Set(s.TrueAirspeed, tas);
        Set(s.UdpAirspeed, Get(XPlaneDatarefs.IndicatedAirspeed) * KnotsToMs);
        Set(s.PneumaticVario, climb);
        if (airspeedUpdated && tas is { } t && climb is { } c)
            Set(s.TeVario, _vario.Update(now, t, c));
        if (NettoFromVerticalWind)
            Set(s.NettoVario, Get(XPlaneDatarefs.WindVertical));

        if (Get(XPlaneDatarefs.WindDirection) is { } wd && Get(XPlaneDatarefs.WindSpeed) is { } ws)
        {
            Set(s.WindDirection, GeoMath.NormalizeDegrees(wd));
            Set(s.WindSpeed, ws);
        }

        Set(s.Pitch, Get(XPlaneDatarefs.Pitch));
        Set(s.Bank, Get(XPlaneDatarefs.Roll));
        Set(s.RollRate, Get(XPlaneDatarefs.RollRate));
        Set(s.PitchRate, Get(XPlaneDatarefs.PitchRate));
        Set(s.YawRate, Get(XPlaneDatarefs.YawRate));
        Set(s.GLoad, Get(XPlaneDatarefs.GLoad));

        var height = Get(XPlaneDatarefs.HeightAboveGround);
        Set(s.HeightAboveGround, height);
        // the generators recognise "on the ground" by the wheel height, X-Plane says it directly
        if (Get(XPlaneDatarefs.OnGround) is { } ground)
            Set(s.WheelHeight, ground > 0.5 ? 0 : Math.Max(1, height ?? 1));

        // zero also means "no tank": only report it after there was water on board
        if (Get(XPlaneDatarefs.Jettison) is { } water && (_hadBallast |= water > 0.5))
            Set(s.WaterBallast, water);
        // number of the notch like in Condor, 0 = first notch. With flaps set between two notches the nearer one counts.
        if (Get(XPlaneDatarefs.HasFlaps) > 0.5 && Get(XPlaneDatarefs.FlapDetents) is { } detents and >= 1 &&
            Get(XPlaneDatarefs.FlapHandle) is { } handle)
            s.Set(s.Flaps, (int)Math.Round(Math.Clamp(handle, 0, 1) * detents, MidpointRounding.AwayFromZero), now, src);
        if (Get(XPlaneDatarefs.Com1) is { } kHz and > 100_000)
            Set(s.RadioFrequency, kHz / 1000);

        if (Get(XPlaneDatarefs.ZuluTime) is { } zulu and >= 0 and < 86_400)
        {
            s.Set(s.TimeOfDay, TimeSpan.FromSeconds(zulu), now, src);
            if (Get(XPlaneDatarefs.LocalDate) is { } day and >= 0 and < 366)
                s.Set(s.Date, UtcDate(now.Year, (int)day, zulu, Get(XPlaneDatarefs.LocalTime) ?? zulu), now, src);
        }
    }

    /// <summary>X-Plane only knows the local date (without year), GPRMC needs the UTC date.</summary>
    internal static DateOnly UtcDate(int year, int localDay, double zulu, double local)
    {
        var offset = local - zulu;
        var days = offset < -43_200 ? -1 : offset > 50_400 ? 1 : 0; // time zones reach from -12 h to +14 h
        return new DateOnly(year, 1, 1).AddDays(localDay + days);
    }

    // ------------------------------------------------------------------ own aircraft and traffic

    /// <summary>Registration and type of the own aircraft, null while unknown.</summary>
    public SpectatePilot? OwnAircraft
    {
        get
        {
            lock (_lock)
            {
                var registration = Text(_registration);
                var name = Text(_aircraftName);
                return registration.Length + name.Length == 0 ? null : new SpectatePilot { Registration = registration, Plane = name };
            }
        }
    }

    private void ApplyTarget(string name, int element, double v, DateTime now)
    {
        var callsign = name == XPlaneDatarefs.TargetCallsign;
        var slot = callsign ? element / XPlaneDatarefs.CallsignLength : element;
        if (slot is < 1 or >= XPlaneDatarefs.TargetSlots)
            return; // slot 0 is the own aircraft
        var t = _targets[slot] ??= new Target();
        _trafficChanged = true;
        if (callsign)
        {
            SetCharacter(t.Callsign, element % XPlaneDatarefs.CallsignLength, v);
            return;
        }
        switch (name)
        {
            case XPlaneDatarefs.TargetId:
                var id = AircraftId(v, slot);
                if (id != t.Id)
                    _targets[slot] = new Target { Id = id }; // another aircraft took over the slot
                break;
            case XPlaneDatarefs.TargetLatitude:
                t.Latitude = v;
                t.PositionTime = now;
                break;
            case XPlaneDatarefs.TargetLongitude: t.Longitude = v; break;
            case XPlaneDatarefs.TargetElevation: t.Elevation = v; break;
            case XPlaneDatarefs.TargetClimbRate: t.ClimbRate = v * FeetPerMinuteToMs; break;
            case XPlaneDatarefs.TargetSpeed: t.Speed = v; break;
            case XPlaneDatarefs.TargetTrack: t.Track = GeoMath.NormalizeDegrees(v); break;
        }
    }

    /// <summary>
    /// 24-bit id of a target. Traffic plugins mark ids of real aircraft with bit 31. As a number that is -2^31 + id, and
    /// X-Plane's floating point reply then has lost the last 7 bits: fill them with the slot, so that ids stay different.
    /// </summary>
    internal static uint AircraftId(double value, int slot)
    {
        const double bit31 = 2147483648;
        if (value is > 0 and <= 0xFFFFFF)
            return (uint)value;
        var id = value < 0 ? value + bit31 : value - bit31;
        return id is >= 0 and <= 0x1000000 ? ((uint)id & 0xFFFF80) | (uint)slot : 0;
    }

    /// <summary>The current traffic if anything changed since the last call, otherwise null.</summary>
    public IReadOnlyList<SpectatePilot>? TakeTraffic(DateTime now)
    {
        lock (_lock)
        {
            if (!_trafficChanged)
                return null;
            _trafficChanged = false;
            var count = Get(XPlaneDatarefs.TargetCount) ?? 0;
            var list = new List<SpectatePilot>();
            for (var slot = 1; slot < _targets.Length; slot++)
            {
                // in use: has an id, or (X-Plane's own AI aircraft) is one of the first "count" slots
                if (_targets[slot] is not { } t || (t.Id == 0 && slot >= count) || now - t.PositionTime > MaxGap)
                    continue;
                if (t.Latitude is not { } lat || t.Longitude is not { } lon || t.Elevation is null || (lat == 0 && lon == 0))
                    continue;
                var climb = t.ClimbRate ?? 0;
                list.Add(new SpectatePilot
                {
                    // decimal: TrafficTracker.FlarmId takes numeric ids unchanged. Slots stay below any real address block.
                    Id = (t.Id != 0 ? t.Id : (uint)slot).ToString(Inv.C),
                    Registration = Text(t.Callsign) is { Length: > 0 } callsign ? callsign : t.Id != 0 ? t.Id.ToString("X6") : $"AI {slot}",
                    Position = new GeoPoint(lat, lon),
                    Altitude = t.Elevation,
                    // V_msc includes the climb rate, FLARM wants the speed over ground
                    Speed = t.Speed is { } speed ? Math.Sqrt(Math.Max(0, speed * speed - climb * climb)) : null,
                    Heading = t.Track,
                    Vario = t.ClimbRate,
                });
            }
            return list;
        }
    }

    private static void SetCharacter(char?[] text, int position, double value)
    {
        if (position >= 0 && position < text.Length)
            text[position] = value is >= 0 and < 256 ? (char)(int)value : '\0';
    }

    /// <summary>The text up to its end, or empty as long as characters are missing.</summary>
    private static string Text(char?[] characters)
    {
        var sb = new StringBuilder();
        foreach (var ch in characters)
        {
            if (ch is null)
                return "";
            if (ch == '\0')
                break;
            if (!char.IsControl(ch.Value))
                sb.Append(ch.Value);
        }
        return sb.ToString().Trim();
    }
}
