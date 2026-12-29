namespace Condor2Nmea.Core.Config;

public sealed class AppSettings
{
    /// <summary>
    /// Where the flight data come from; only the inputs of this simulator are opened. Fixed by the program:
    /// Condor2NMEA reads Condor, Xplane2nmea reads X-Plane.
    /// </summary>
    public SimulatorKind Simulator { get; set; } = SimulatorKind.Condor;
    public CondorSettings Condor { get; set; } = new();
    public XPlaneSettings XPlane { get; set; } = new();
    public SerialInputSettings Serial { get; set; } = new();
    public UdpInputSettings Udp { get; set; } = new();
    public SpectateSettings Spectate { get; set; } = new();
    public RateSettings Rates { get; set; } = new();
    public List<OutputSettings> Outputs { get; set; } = new()
    {
        new OutputSettings
        {
            Name = "XCSoar (TCP-Server 4353)",
            Kind = OutputKind.TcpServer,
            Port = 4353,
            Preset = ProfilePreset.XCSoarCondor3,
            Profile = OutputProfile.FromPreset(ProfilePreset.XCSoarCondor3),
        },
        new OutputSettings
        {
            Name = "Cloudbase (TCP-Server 4354)",
            Kind = OutputKind.TcpServer,
            Port = 4354,
            Preset = ProfilePreset.Cloudbase,
            Profile = OutputProfile.FromPreset(ProfilePreset.Cloudbase),
        },
    };
    public Com0comSettings Com0com { get; set; } = new();
    public RecordingSettings Recording { get; set; } = new();
    public CollisionSettings Collision { get; set; } = new();
    /// <summary>Start the bridge automatically when the app starts.</summary>
    public bool AutoStart { get; set; } = true;
    public UiSettings Ui { get; set; } = new();
}

/// <summary>Window and convenience settings of the desktop app.</summary>
public sealed class UiSettings
{
    /// <summary>Last window position and size (device independent pixels); null = centred default.</summary>
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    /// <summary>Minimizing hides the window; the program keeps running as icon in the notification area.</summary>
    public bool MinimizeToTray { get; set; } = true;
    /// <summary>Start in the notification area (only once the setup is complete).</summary>
    public bool StartMinimized { get; set; }
    /// <summary>Ask GitHub at start whether a newer version exists.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>A flight computer was connected at least once (setup step 5 done; the app then starts on the overview).</summary>
    public bool DeviceEverConnected { get; set; }
}

public enum SimulatorKind
{
    /// <summary>Condor 3 (NMEA over COM port, UDP, Spectate).</summary>
    Condor,
    /// <summary>X-Plane 12 over its built-in UDP interface.</summary>
    XPlane,
}

public sealed class XPlaneSettings
{
    /// <summary>Computer X-Plane runs on.</summary>
    public string Host { get; set; } = "127.0.0.1";
    /// <summary>Port X-Plane receives on (X-Plane: Settings → Network).</summary>
    public int Port { get; set; } = 49000;
    /// <summary>Forward other aircraft (AI, LiveTraffic, online networks) as FLARM traffic.</summary>
    public bool Traffic { get; set; } = true;
    /// <summary>Send X-Plane's vertical wind as netto. X-Plane does not document whether it contains the thermals.</summary>
    public bool NettoFromVerticalWind { get; set; }
}

public sealed class CondorSettings
{
    /// <summary>Condor 3 installation folder (contains Condor.exe, Settings\, Logs\).</summary>
    public string InstallPath { get; set; } = @"C:\Condor3";
    /// <summary>LXWP0 wind direction from Condor is "blowing to" (Condor 1/2). Condor 3: false.</summary>
    public bool InputWindDirectionIsTo { get; set; }
}

public sealed class SerialInputSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// Port the program reads. With com0com this is the internal side of the pair (e.g. "CNCB0"),
    /// Condor writes to the other side (e.g. "COM9").
    /// </summary>
    public string PortName { get; set; } = "CNCB0";
    public int BaudRate { get; set; } = 4800;
}

public sealed class UdpInputSettings
{
    public bool Enabled { get; set; } = true;
    public string BindAddress { get; set; } = "127.0.0.1";
    /// <summary>Must match [Connection] Port in Condor's UDP.ini.</summary>
    public int Port { get; set; } = 55278;
    /// <summary>Forward every received UDP datagram unchanged to these "host:port" targets (e.g. motion platforms).</summary>
    public List<string> ForwardTargets { get; set; } = new();
}

public enum SpectateMode
{
    Off,
    /// <summary>Read Condor\Logs\Spectate.json (works while flying multiplayer).</summary>
    File,
    /// <summary>Poll http://localhost:8080/allPilots (Condor in Spectate! mode).</summary>
    Http,
}

public sealed class SpectateSettings
{
    public SpectateMode Mode { get; set; } = SpectateMode.File;
    /// <summary>Empty = &lt;Condor&gt;\Logs\Spectate.json</summary>
    public string FilePath { get; set; } = "";
    public string HttpUrl { get; set; } = "http://localhost:8080/allPilots";
    public int PollIntervalMs { get; set; } = 1000;
    /// <summary>Competition number of the own glider. Empty = detect automatically.</summary>
    public string OwnCn { get; set; } = "";
    public bool AutoDetectOwnShip { get; set; } = true;
    public double MaxRangeKm { get; set; } = 50;
    public bool Extrapolate { get; set; } = true;
    /// <summary>
    /// Not FLARM ICD conform: "HEXID!CN" in the PFLAA ID (XCSoar extension). Cloudbase and other ICD conform
    /// readers drop such targets. The competition number is sent via PFLAM anyway. (Replaces the former
    /// AppendCnToFlarmId, which was on by default.)
    /// </summary>
    public bool NonStandardCnInFlarmId { get; set; }
    /// <summary>Use the own glider from Spectate as position source if NMEA is missing.</summary>
    public bool UseAsPositionFallback { get; set; } = true;
}

public sealed class RateSettings
{
    public double GpsHz { get; set; } = 1;
    public double VarioHz { get; set; } = 2;
    public double FlarmHz { get; set; } = 1;
    /// <summary>$PCBC,INFO (own glider and race) is repeated this often.</summary>
    public double CloudbaseInfoIntervalSeconds { get; set; } = 5;
    /// <summary>$PFLAM name messages for every target are repeated this often.</summary>
    public double FlarmNamesIntervalSeconds { get; set; } = 10;
}

public enum OutputKind
{
    /// <summary>Listen on a port, any number of clients (XCSoar port type "TCP client").</summary>
    TcpServer,
    /// <summary>Connect to a listening program (XCSoar port type "TCP port").</summary>
    TcpClient,
    /// <summary>Send datagrams to host:port (XCSoar port type "UDP port").</summary>
    Udp,
}

public sealed class OutputSettings
{
    public string Name { get; set; } = "Ausgang";
    public bool Enabled { get; set; } = true;
    public OutputKind Kind { get; set; } = OutputKind.TcpServer;
    public string Host { get; set; } = "";
    public int Port { get; set; } = 4353;
    public ProfilePreset Preset { get; set; } = ProfilePreset.XCSoarCondor3;
    public OutputProfile Profile { get; set; } = OutputProfile.FromPreset(ProfilePreset.XCSoarCondor3);

    /// <summary>The profile actually used: the preset, or <see cref="Profile"/> for <see cref="ProfilePreset.Custom"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public OutputProfile EffectiveProfile
    {
        get
        {
            if (Preset == ProfilePreset.Custom)
                return Profile.Clone();
            var p = OutputProfile.FromPreset(Preset);
            p.WindDirectionTo = Profile.WindDirectionTo;
            return p;
        }
    }
}

public sealed class Com0comSettings
{
    /// <summary>Folder containing setupc.exe. Empty = auto-detect.</summary>
    public string InstallPath { get; set; } = "";
}

public sealed class RecordingSettings
{
    public bool Enabled { get; set; }
    /// <summary>Empty = "recordings" next to the settings</summary>
    public string Directory { get; set; } = "";
}

public sealed class CollisionSettings
{
    /// <summary>Compute FLARM-like collision warnings (PFLAA/PFLAU alarm levels) for multiplayer traffic.</summary>
    public bool Enabled { get; set; } = true;
}
