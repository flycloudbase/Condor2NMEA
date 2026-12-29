using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Condor2Nmea.Core.Config;
using Condor2Nmea.Core.Model;
using Condor2Nmea.Core.Network;
using Condor2Nmea.Core.Setup;
using Condor2Nmea.Runtime;
using Condor2Nmea.Runtime.Network;
using Condor2Nmea.Runtime.Updates;
using Condor2Nmea.Runtime.XPlane;
using Xplane2Nmea.App.Controls;

namespace Xplane2Nmea.App.ViewModels;

/// <summary>State of the whole window.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    public const int OverviewPage = 0, SetupPage = 1, SettingsPage = 4;
    private const int MaxMonitorLines = 1000;
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _timer;
    private readonly ConcurrentQueue<MonitorEntry> _monitorQueue = new();
    private readonly string? _replayFile;
    private readonly bool _isolated;
    private BridgeEngine? _engine;
    private bool _xplaneRunning;
    private int _tick;

    /// <param name="replayFile">Play this recording instead of asking X-Plane.</param>
    /// <param name="isolated">Test mode: default settings, nothing is saved, no firewall and update check.</param>
    public MainViewModel(string? replayFile = null, bool isolated = false)
    {
        _replayFile = replayFile;
        _isolated = isolated;
        Settings = LoadSettings();
        Outputs = new ObservableCollection<OutputEditor>(Settings.Outputs.Select(o => new OutputEditor(o)));
        Addresses = LocalAddresses.Get();
        _pageIndex = Settings.Ui.DeviceEverConnected || isolated ? OverviewPage : SetupPage;

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Refresh());
        _timer.Start();
        if (Settings.AutoStart || isolated)
            StartEngine();
        Refresh();
        if (!isolated)
        {
            _ = CheckFirewall();
            _ = CheckForUpdates();
        }
    }

    // ================================================================== navigation

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverview), nameof(IsSetup), nameof(IsTraffic), nameof(IsMonitor), nameof(IsSettings))]
    private int _pageIndex;

    public bool IsOverview => PageIndex == OverviewPage;
    public bool IsSetup => PageIndex == SetupPage;
    public bool IsTraffic => PageIndex == 2;
    public bool IsMonitor => PageIndex == 3;
    public bool IsSettings => PageIndex == SettingsPage;

    [RelayCommand] private void ShowSetup() => PageIndex = SetupPage;
    [RelayCommand] private void ShowSettings() => PageIndex = SettingsPage;

    // ================================================================== settings

    public AppSettings Settings { get; }
    public ObservableCollection<OutputEditor> Outputs { get; }

    /// <summary>Addresses of this computer, the one a phone can most likely reach first.</summary>
    public IReadOnlyList<AdapterAddress> Addresses { get; }
    public string PrimaryAddress => Addresses.FirstOrDefault()?.Address.ToString() ?? "IP-Adresse dieses Computers";
    public string PrimaryAdapter => Addresses.FirstOrDefault()?.Label ?? "Kein Netzwerk gefunden";
    public string OtherAddresses => string.Join("\n", Addresses.Skip(1).Select(a => $"{a.Address}  –  {a.Label}"));
    public bool HasOtherAddresses => Addresses.Count > 1;

    public string XPlaneHost
    {
        get => Settings.XPlane.Host;
        set { Settings.XPlane.Host = string.IsNullOrWhiteSpace(value) ? "127.0.0.1" : value.Trim(); OnPropertyChanged(); }
    }

    public string XPlanePort
    {
        get => Settings.XPlane.Port.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, out var p) && p is > 0 and < 65536)
                Settings.XPlane.Port = p;
            OnPropertyChanged();
        }
    }

    public decimal? GpsHz { get => (decimal)Settings.Rates.GpsHz; set { Settings.Rates.GpsHz = Rate(value); OnPropertyChanged(); } }
    public decimal? VarioHz { get => (decimal)Settings.Rates.VarioHz; set { Settings.Rates.VarioHz = Rate(value); OnPropertyChanged(); } }
    private static double Rate(decimal? value) => (double)Math.Clamp(value ?? 1, 1, 10);

    public string RecordingFolder => Path.Combine(SettingsStore.AppDataDirectory, "recordings");

    [ObservableProperty] private string _saveStatus = "";

    private AppSettings LoadSettings()
    {
        var s = new AppSettings();
        if (!_isolated)
        {
            try
            {
                s = SettingsStore.Load();
            }
            catch (Exception ex)
            {
                SaveStatus = "Einstellungen konnten nicht gelesen werden, es gelten die Standardwerte: " + ex.Message;
            }
        }
        s.Simulator = SimulatorKind.XPlane;
        return s;
    }

    private void SaveSettings()
    {
        Settings.Outputs = Outputs.Select(o => o.Settings).ToList();
        if (!_isolated)
            SettingsStore.Save(Settings);
    }

    [RelayCommand]
    private async Task SaveAndApply()
    {
        try
        {
            SaveSettings();
            if (IsRunning)
            {
                await StopEngine();
                StartEngine();
            }
            _ = CheckFirewall();
            SaveStatus = $"Gespeichert um {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            SaveStatus = "Speichern fehlgeschlagen: " + ex.Message;
        }
    }

    [RelayCommand]
    private void AddOutput()
    {
        var port = 4353;
        while (Outputs.Any(o => o.Settings.Port == port)) port++;
        Outputs.Add(new OutputEditor(new OutputSettings { Name = $"Ausgang {Outputs.Count + 1}", Port = port }));
    }

    [RelayCommand]
    private void RemoveOutput(OutputEditor output) => Outputs.Remove(output);

    /// <summary>Set by the window: puts a text on the clipboard.</summary>
    public Func<string, Task>? Clipboard { get; set; }
    /// <summary>Set by the window: opens a web page.</summary>
    public Func<Uri, Task>? Browser { get; set; }

    [RelayCommand]
    private Task CopyText(string text) => Clipboard?.Invoke(text) ?? Task.CompletedTask;

    // ================================================================== engine

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartStopText))]
    private bool _isRunning;

    public bool IsReplay => _replayFile is not null;
    public string StartStopText => IsRunning ? "Stoppen" : "Starten";

    [RelayCommand]
    private async Task StartStop()
    {
        if (IsRunning)
            await StopEngine();
        else
            StartEngine();
        Refresh();
    }

    private void StartEngine()
    {
        if (_engine is not null)
            return;
        var engine = new BridgeEngine(Settings, _replayFile);
        engine.Monitor += _monitorQueue.Enqueue;
        engine.Start();
        _engine = engine;
        IsRunning = true;
        OutputCards.Clear();
        foreach (var o in engine.Outputs)
            OutputCards.Add(new OutputCard(o.Settings.Name));
    }

    private async Task StopEngine()
    {
        var engine = _engine;
        _engine = null;
        IsRunning = false;
        if (engine is not null)
            await engine.StopAsync();
    }

    /// <summary>The program ends: cancel the subscriptions, otherwise X-Plane keeps sending.</summary>
    public void Shutdown()
    {
        _timer.Stop();
        try { SaveSettings(); } catch (Exception) { /* nothing left to tell the user */ }
        if (_engine is { } engine)
            Task.Run(engine.StopAsync).Wait(TimeSpan.FromSeconds(6));
    }

    // ================================================================== overview

    public HeroStatus Hero { get; } = new();

    public IReadOnlyList<SourceCard> SourceCards { get; } = new SourceCard[]
    {
        new("X-Plane 12", "Position, Höhe, Fahrt, Vario, Wind, Lage und Wölbklappen über das Netzwerk"),
        new("Verkehr", "KI-Flugzeuge und Verkehr aus Plugins als FLARM-Ziele"),
    };

    public ObservableCollection<OutputCard> OutputCards { get; } = new();

    public IReadOnlyList<InstrumentTile> Instruments { get; } = new InstrumentTile[]
    {
        new("Höhe", "m", "Höhe über Meer"),
        new("Fahrt (TAS)", "km/h", "Wahre Fahrt durch die Luft"),
        new("Vario", "m/s", "Steigen und Sinken, TE-kompensiert"),
        new("Wind", "km/h", "Richtung, aus der der Wind kommt, und Stärke"),
        new("Grundgeschw.", "km/h", "Geschwindigkeit über Grund"),
        new("Wölbklappe", "", "Raste des Klappenhebels, 0 = erste Stellung. Leer bei Flugzeugen ohne Wölbklappen."),
        new("Netto", "m/s", "Bewegung der Luftmasse. Experimentell, in den Einstellungen einschalten."),
        new("Verkehr", "", "Andere Flugzeuge im Umkreis"),
    };

    [ObservableProperty] private string _positionText = "";
    [ObservableProperty] private bool _dataReceived;
    [ObservableProperty] private bool _deviceConnected;

    private DateTime? _noDeviceSince;

    private void Refresh()
    {
        if (_tick++ % 4 == 0)
            _xplaneRunning = XPlaneInstallation.IsRunning();
        DrainMonitor();
        var now = DateTime.UtcNow;
        var engine = _engine;
        var snap = engine?.State.Snapshot(now) ?? new FlightSnapshot { Taken = now };
        UpdateSources(engine, now);
        UpdateOutputs(engine, now);
        UpdateTraffic(engine, snap, now);
        UpdateInstruments(snap);
        UpdateHero(engine, now);
        if (DeviceConnected && !Settings.Ui.DeviceEverConnected && !_isolated)
        {
            Settings.Ui.DeviceEverConnected = true;
            try { SettingsStore.Save(Settings); } catch (Exception) { /* saved on exit */ }
        }
    }

    private bool IsLocal => Settings.XPlane.Host is "127.0.0.1" or "localhost";
    private const string NetworkHint = "In X-Plane unter Einstellungen › Netzwerk eingehende Verbindungen erlauben („Accept incoming connections“).";

    private void UpdateSources(BridgeEngine? engine, DateTime now)
    {
        var (xplane, traffic) = (SourceCards[0], SourceCards[1]);
        if (engine is null)
        {
            DataReceived = false;
            xplane.Set(Health.Off, "Gestoppt");
            traffic.Set(Health.Off, "Gestoppt");
            return;
        }
        var input = engine.XPlaneInput.Snapshot(now);
        var source = engine.Sources.FirstOrDefault()?.Stats.Snapshot(now);
        DataReceived = input.Age < Fresh;
        if (DataReceived)
            xplane.Set(Health.Good, "Empfängt Daten", $"{input.Count:N0} Nachrichten", $"{input.RateHz:0.#} Hz");
        else if (source?.State == ChannelState.Error)
            xplane.Set(Health.Error, "Fehler", source.Message);
        else
            xplane.Set(Health.Waiting, input.Age is null ? "Wartet" : "Keine Daten mehr",
                IsLocal && !_xplaneRunning ? "X-Plane läuft nicht." : NetworkHint);

        var count = engine.Traffic.PilotCount;
        if (!Settings.XPlane.Traffic && !IsReplay)
            traffic.Set(Health.Off, "Aus", "In den Einstellungen ausgeschaltet");
        else if (count > 0 && DataReceived)
            traffic.Set(Health.Good, "Empfängt Daten", count == 1 ? "1 Flugzeug" : $"{count} Flugzeuge");
        else
            traffic.Set(Health.Waiting, "Kein Verkehr", "Derzeit meldet X-Plane keine anderen Flugzeuge.");
    }

    private void UpdateOutputs(BridgeEngine? engine, DateTime now)
    {
        if (engine is null)
        {
            OutputCards.Clear();
            DeviceConnected = false;
            return;
        }
        var connected = false;
        for (var i = 0; i < engine.Outputs.Count && i < OutputCards.Count; i++)
        {
            var output = engine.Outputs[i];
            var card = OutputCards[i];
            var state = output.Stats.Snapshot(now);
            var clients = output.ClientCount;
            var failed = state.State == ChannelState.Error;
            connected |= clients > 0;
            card.WaitingSince = clients > 0 || failed ? null : card.WaitingSince ?? now;
            var waiting = now - (card.WaitingSince ?? now);
            var port = output.Settings.Port;
            var host = output.Settings.Host;
            card.Port = port.ToString(CultureInfo.InvariantCulture);
            card.Problem = "";
            switch (output.Settings.Kind)
            {
                case OutputKind.TcpServer:
                    card.Host = PrimaryAddress;
                    card.State = failed ? state.Message : clients switch
                    {
                        0 => waiting > TimeSpan.FromMinutes(1) ? $"Wartet auf Verbindung ({StatusTexts.Since(waiting)})" : "Wartet auf Verbindung",
                        1 => "1 Gerät verbunden",
                        _ => $"{clients} Geräte verbunden",
                    };
                    card.Instruction = $"Im Flugcomputer als „TCP-Client“ mit {PrimaryAddress}, Port {port} verbinden.";
                    if (failed)
                        card.Problem = $"Port {port} ist belegt. Läuft Xplane2nmea oder Condor2NMEA schon?";
                    else if (clients == 0 && DataReceived && waiting > TimeSpan.FromMinutes(2))
                        card.Problem = "Kein Gerät verbunden. Häufige Ursachen: andere IP-Adresse, anderer Port, Firewall, Gast-WLAN.";
                    break;
                case OutputKind.TcpClient:
                    card.Host = host;
                    card.State = clients > 0 ? "Verbunden" : "Verbinde …";
                    card.Instruction = $"Im Flugcomputer einen „TCP-Port“ {port} öffnen.";
                    if (clients == 0 && waiting > TimeSpan.FromMinutes(2))
                        card.Problem = $"{host} antwortet nicht. Ist im Flugcomputer der TCP-Port {port} geöffnet?";
                    break;
                default:
                    card.Host = host;
                    card.State = failed ? state.Message : "Sendet";
                    card.Instruction = $"Im Flugcomputer einen „UDP-Port“ {port} öffnen.";
                    break;
            }
            card.Health = failed ? Health.Error : clients > 0 || output.Settings.Kind == OutputKind.Udp ? Health.Good : Health.Waiting;
        }
        DeviceConnected = connected;
    }

    private static string Number(double? v, string format) => v is { } x ? x.ToString(format, CultureInfo.CurrentCulture) : "–";

    private void UpdateInstruments(FlightSnapshot s)
    {
        Instruments[0].Value = Number(s.BaroAltitude, "N0");
        Instruments[1].Value = Number(s.TrueAirspeed * 3.6, "0");
        Instruments[2].Value = Number(s.TeVario, "+0.0;-0.0;0.0");
        Instruments[3].Value = s.WindDirection is { } wd && s.WindSpeed is { } ws ? $"{wd:0}° / {ws * 3.6:0}" : "–";
        Instruments[4].Value = Number(s.GroundSpeed * 3.6, "0");
        Instruments[5].Value = s.Flaps?.ToString(CultureInfo.CurrentCulture) ?? "–";
        Instruments[6].Value = Number(s.NettoVario, "+0.0;-0.0;0.0");
        Instruments[7].Value = _engine is null ? "–" : Traffic.Count.ToString(CultureInfo.CurrentCulture);
        PositionText = s.Position is { } p
            ? $"{Math.Abs(p.Latitude):0.0000}° {(p.Latitude >= 0 ? "N" : "S")}  {Math.Abs(p.Longitude):0.0000}° {(p.Longitude >= 0 ? "O" : "W")}" +
              (s.TimeOfDay is { } t ? $"   ·   Sim-Zeit {t:hh\\:mm\\:ss} UTC" : "")
            : "Keine Position";
    }

    private void UpdateHero(BridgeEngine? engine, DateTime now)
    {
        _noDeviceSince = DataReceived && !DeviceConnected ? _noDeviceSince ?? now : null;
        if (engine is null)
            Hero.Set(Health.Off, "Gestoppt", "Mit „Starten“ beginnt Xplane2nmea, Daten zu empfangen und weiterzugeben.");
        else if (!DataReceived && IsLocal && !_xplaneRunning)
            Hero.Set(Health.Waiting, "Warte auf X-Plane", "X-Plane läuft nicht. Starte X-Plane und einen Flug, die Daten erscheinen dann von selbst.");
        else if (!DataReceived)
            Hero.Set(Health.Waiting, "X-Plane antwortet nicht",
                $"Ist ein Flug geladen? Falls ja: {NetworkHint} Xplane2nmea fragt {Settings.XPlane.Host}, Port {Settings.XPlane.Port}.", true);
        else if (DeviceConnected)
            Hero.Set(Health.Good, "Alles verbunden", "Daten aus X-Plane werden empfangen und an den Flugcomputer weitergegeben. Guten Flug!");
        else if (FirewallBlocks)
            Hero.Set(Health.Waiting, "Kein Flugcomputer verbunden",
                "X-Plane sendet. Die Windows-Firewall lässt Verbindungen von Handy oder Tablet noch nicht zu.", true);
        else if (now - _noDeviceSince > TimeSpan.FromMinutes(2))
            Hero.Set(Health.Waiting, "Kein Flugcomputer verbunden",
                "X-Plane sendet, aber kein Gerät hat sich verbunden. Häufige Ursachen: falsche IP-Adresse, anderer Port, Gast-WLAN.", true);
        else
            Hero.Set(Health.Waiting, "Daten kommen an",
                $"X-Plane sendet. Jetzt den Flugcomputer verbinden: IP-Adresse {PrimaryAddress}, Port siehe Ausgänge unten.");
    }

    // ================================================================== firewall

    public bool IsWindows { get; } = OperatingSystem.IsWindows();
    [ObservableProperty] private string _firewallText = OperatingSystem.IsWindows()
        ? "Firewall wird geprüft …"
        : "Fragt macOS, ob Xplane2nmea eingehende Netzwerkverbindungen annehmen darf: „Erlauben“ wählen.";
    [ObservableProperty] private bool _firewallBlocks;
    [ObservableProperty] private bool _firewallBusy;

    private IReadOnlyList<int> ServerPorts =>
        Settings.Outputs.Where(o => o.Enabled && o.Kind == OutputKind.TcpServer).Select(o => o.Port).Distinct().ToList();

    private async Task CheckFirewall()
    {
        if (!IsWindows || _isolated)
            return;
        var status = await FirewallManager.CheckAsync();
        var ports = ServerPorts;
        FirewallBlocks = status is not null && !status.Allows(ports);
        FirewallText = status is null
            ? "Die Windows-Firewall konnte nicht abgefragt werden. „Firewall freigeben“ legt die Regel trotzdem an."
            : FirewallBlocks
                ? $"Port {string.Join(" und ", ports)} ist noch nicht freigegeben. Handy oder Tablet erreichen den PC dann nicht."
                : $"Port {string.Join(" und ", ports)} ist für Geräte im Netzwerk freigegeben.";
    }

    [RelayCommand]
    private async Task FixFirewall()
    {
        FirewallBusy = true;
        try
        {
            await FirewallManager.FixAsync(ServerPorts);
            await CheckFirewall();
        }
        catch (Exception ex)
        {
            FirewallText = ex.Message;
        }
        finally
        {
            FirewallBusy = false;
        }
    }

    // ================================================================== updates

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateText))]
    private ReleaseInfo? _update;

    public bool HasUpdate => Update is not null;
    public string UpdateText => Update is { } u ? $"{u.Name} ist verfügbar, du verwendest Version {UpdateChecker.CurrentVersionText}." : "";
    public string VersionText { get; } = "Version " + UpdateChecker.CurrentVersionText;

    private async Task CheckForUpdates()
    {
        if (Settings.Ui.CheckForUpdates)
            Update = await UpdateChecker.CheckAsync();
    }

    [RelayCommand]
    private Task OpenUpdate() => Browser?.Invoke(new Uri(Update?.Url ?? UpdateChecker.ReleasesPage)) ?? Task.CompletedTask;

    [RelayCommand]
    private void DismissUpdate() => Update = null;

    // ================================================================== traffic

    public ObservableCollection<TrafficRow> Traffic { get; } = new();
    public static IReadOnlyList<Option<double>> RangeOptions { get; } =
        new[] { 2.0, 5, 10, 25, 50 }.Select(km => new Option<double>(km, $"{km:0} km")).ToList();

    [ObservableProperty] private IReadOnlyList<RadarTarget> _radarTargets = Array.Empty<RadarTarget>();
    [ObservableProperty] private Option<double> _range = RangeOptions[2];
    [ObservableProperty] private string _trafficInfo = "";
    [ObservableProperty] private bool _hasTraffic;
    [ObservableProperty] private string _collisionText = "";
    [ObservableProperty] private bool _hasCollisionWarning;

    private void UpdateTraffic(BridgeEngine? engine, FlightSnapshot snap, DateTime now)
    {
        var targets = engine?.Traffic.GetTargets(now, snap) ?? Array.Empty<Condor2Nmea.Core.Traffic.TrafficTarget>();
        var alarms = engine?.CurrentAlarms ?? new Dictionary<uint, int>();
        TrafficInfo = engine?.Traffic.PilotCount switch
        {
            null => "Die Brücke ist gestoppt.",
            0 => "X-Plane meldet keine anderen Flugzeuge.",
            1 => "1 Flugzeug aus X-Plane",
            var n => $"{n} Flugzeuge aus X-Plane",
        };
        HasTraffic = targets.Count > 0;
        RadarTargets = targets.Select(t => new RadarTarget(t.RelativeNorth, t.RelativeEast, t.RelativeVertical,
            t.Pilot.DisplayName, t.Pilot.Heading, alarms.GetValueOrDefault(t.HexId))).ToList();
        var worst = targets.Select(t => alarms.GetValueOrDefault(t.HexId)).DefaultIfEmpty().Max();
        HasCollisionWarning = worst > 0;
        CollisionText = worst == 0 ? "" : $"FLARM-Warnung Stufe {worst}: " +
            string.Join(", ", targets.Where(t => alarms.GetValueOrDefault(t.HexId) == worst).Select(t => t.Pilot.DisplayName));

        var rows = targets.Select(t => new TrafficRow(t.Pilot.DisplayName, Number(t.Distance / 1000, "0.0") + " km",
            Number(t.Bearing, "0") + "°", Number(t.RelativeVertical, "+0;-0;0") + " m", Number(t.Altitude, "N0") + " m",
            Number(t.Pilot.Speed * 3.6, "0") + " km/h", Number(t.Pilot.Vario, "+0.0;-0.0;0.0") + " m/s",
            alarms.GetValueOrDefault(t.HexId) is var level and > 0 ? $"⚠ {level}" : "")).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i >= Traffic.Count)
                Traffic.Add(rows[i]);
            else if (Traffic[i] != rows[i])
                Traffic[i] = rows[i];
        }
        while (Traffic.Count > rows.Count)
            Traffic.RemoveAt(Traffic.Count - 1);
    }

    // ================================================================== monitor

    public ObservableCollection<MonitorRow> Monitor { get; } = new();
    [ObservableProperty] private bool _monitorPaused;
    [ObservableProperty] private bool _monitorShowIn = true;
    [ObservableProperty] private bool _monitorShowOut = true;
    [ObservableProperty] private bool _monitorShowInfo = true;
    [ObservableProperty] private string _monitorFilter = "";

    /// <summary>New lines were added (the page scrolls to the end).</summary>
    public event Action? MonitorAppended;

    [RelayCommand]
    private void ClearMonitor() => Monitor.Clear();

    private void DrainMonitor()
    {
        var added = 0;
        var filter = MonitorFilter ?? "";
        while (_monitorQueue.TryDequeue(out var e))
        {
            if (MonitorPaused || added > 400)
                continue;
            var (shown, label) = e.Direction switch
            {
                MonitorDirection.In => (MonitorShowIn, "EIN"),
                MonitorDirection.Out => (MonitorShowOut, "AUS"),
                MonitorDirection.Error => (MonitorShowInfo, "FEHLER"),
                _ => (MonitorShowInfo, "INFO"),
            };
            if (!shown || !(e.Text.Contains(filter, StringComparison.OrdinalIgnoreCase) || e.Channel.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                continue;
            Monitor.Add(new MonitorRow(e.Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), label, e.Channel, e.Text,
                e.Direction == MonitorDirection.In, e.Direction == MonitorDirection.Info, e.Direction == MonitorDirection.Error));
            added++;
        }
        while (Monitor.Count > MaxMonitorLines)
            Monitor.RemoveAt(0);
        if (added > 0)
            MonitorAppended?.Invoke();
    }
}
