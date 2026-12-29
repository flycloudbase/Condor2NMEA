using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Condor2Nmea.App.Controls;
using Condor2Nmea.Core.Config;
using Condor2Nmea.Core.Model;
using Condor2Nmea.Core.Network;
using Condor2Nmea.Core.Setup;
using Condor2Nmea.Runtime;
using Condor2Nmea.Runtime.CondorFiles;
using Condor2Nmea.Runtime.XPlane;
using Wpf.Ui.Controls;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace Condor2Nmea.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private const int MaxMonitorLines = 1500;
    private readonly DispatcherTimer _timer;
    private readonly ConcurrentQueue<MonitorEntry> _monitorQueue = new();
    private readonly string? _replayFile;
    private readonly bool _isolated;
    private BridgeEngine? _engine;
    private bool _condorRunningBeforePort;
    private int _tick;

    public MainViewModel(string? replayFile = null, bool isolated = false, SimulatorKind? simulator = null)
    {
        _replayFile = replayFile;
        _isolated = isolated;
        Settings = LoadSettings();
        if (simulator is { } chosen)
            Settings.Simulator = chosen;
        Outputs = new ObservableCollection<OutputEditor>(Settings.Outputs.Select(o => new OutputEditor(o)));
        _forwardTargets = string.Join(Environment.NewLine, Settings.Udp.ForwardTargets);
        LocalAddresses = GetLocalAddresses().ToList();
        ComPort = new ComPortViewModel(this);

        RebuildSourceCards();
        RebuildWizardSteps();
        CurrentStep = FirstStep;

        Instruments = new ObservableCollection<InstrumentTile>
        {
            new("Höhe", "m", SymbolRegular.ArrowTrendingLines24, "Höhe über Meer aus dem Simulator"),
            new("Fahrt (TAS)", "km/h", SymbolRegular.TopSpeed24, "Wahre Fahrt durch die Luft"),
            new("Vario", "m/s", SymbolRegular.ArrowSwap24, "Steigen und Sinken mit TE-Kompensation"),
            new("Netto", "m/s", SymbolRegular.DataLine24, "Bewegung der Luftmasse (Vario ohne Eigensinken). Condor: nur über UDP; X-Plane: experimentell, in den Einstellungen einschalten"),
            new("Wind", "", SymbolRegular.Navigation24, "Windrichtung (woher) und Windstärke aus dem Simulator"),
            new("Grundgeschw.", "km/h", SymbolRegular.Location24, "Geschwindigkeit über Grund aus der GPS-Position"),
            new("MacCready", "m/s", SymbolRegular.Flash24, "In Condor eingestellter MacCready-Wert, nur über UDP mit erweiterten Daten (X-Plane hat keinen)"),
            new("Verkehr", "Flugzeuge", SymbolRegular.People24, "Andere Flugzeuge im Umkreis, als FLARM-Verkehr weitergegeben"),
        };

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        RefreshUdpIni();
        Refresh();
        if (!_isolated)
        {
            _ = CheckFirewall();
            _ = CheckForUpdatesAsync();
        }
    }

    // ================================================================== simulator

    public static IReadOnlyList<Option<SimulatorKind>> SimulatorOptions { get; } = new[]
    {
        new Option<SimulatorKind>(SimulatorKind.Condor, "Condor 3"),
        new Option<SimulatorKind>(SimulatorKind.XPlane, "X-Plane 12"),
    };

    public bool IsXPlane => Settings.Simulator == SimulatorKind.XPlane;
    public bool IsCondor => !IsXPlane;
    public string SimulatorName => IsXPlane ? "X-Plane" : "Condor";
    public string SourcesTitle => $"Eingänge aus {SimulatorName}";
    public string DashboardSubtitle =>
        $"Condor2NMEA sammelt die Daten aus {(IsXPlane ? "X-Plane 12" : "Condor 3")} und gibt sie als NMEA an deinen Flugcomputer weiter.";
    public string NoTrafficText => IsXPlane
        ? "Andere Flugzeuge erscheinen hier und als FLARM-Ziele im Flugcomputer: KI-Flugzeuge von X-Plane, Schleppflugzeuge und Verkehr aus Plugins wie LiveTraffic."
        : "Andere Flugzeuge erscheinen hier und als FLARM-Ziele im Flugcomputer, sobald du online im Multiplayer fliegst.";

    /// <summary>The simulator; a change takes effect immediately and is saved.</summary>
    public SimulatorKind SelectedSimulator
    {
        get => Settings.Simulator;
        set
        {
            if (value != Settings.Simulator)
                _ = ChangeSimulator(value);
        }
    }

    private async Task ChangeSimulator(SimulatorKind simulator)
    {
        Settings.Simulator = simulator;
        // before the first await: the refresh timer keeps running and expects the cards of the current simulator
        RebuildSourceCards();
        RebuildWizardSteps();
        _tick = 0; // look for the other program at once
        _autoAdvanceAt = null;
        CondorDataReceived = false;
        CurrentStep = Progress.FirstOpenStep();
        OnPropertyChanged(string.Empty); // nearly every text depends on it
        try { SaveSettings(); } catch (Exception) { /* keeps working, saved on exit */ }
        if (IsRunning)
        {
            await StopEngine();
            StartEngine();
        }
        else
        {
            Refresh();
        }
    }

    private void RebuildSourceCards()
    {
        SourceCards.Clear();
        if (IsXPlane)
        {
            SourceCards.Add(new("X-Plane 12", SymbolRegular.Gauge24, "Position, Höhe, Fahrt, Vario, Wind, Lage und G-Last über das Netzwerk"));
            SourceCards.Add(new("Verkehr", SymbolRegular.People24, "KI-Flugzeuge und Verkehr aus Plugins als FLARM-Verkehr"));
            return;
        }
        SourceCards.Add(new("Condor NMEA", SymbolRegular.SerialPort24, "Position, Höhe, Fahrt, Vario und Wind über den virtuellen COM-Port"));
        SourceCards.Add(new("Condor UDP", SymbolRegular.Gauge24, "Netto, Lage, G-Last, MacCready und mehr aus UDP.ini"));
        SourceCards.Add(new("Multiplayer", SymbolRegular.People24, "Andere Segelflugzeuge aus Spectate.json als FLARM-Verkehr"));
    }

    // ================================================================== settings

    public AppSettings Settings { get; }
    public ObservableCollection<OutputEditor> Outputs { get; }
    public ComPortViewModel ComPort { get; }
    /// <summary>IPv4 addresses of this PC, best first (WLAN/LAN before VPN adapters such as Hamachi).</summary>
    public IReadOnlyList<AdapterAddress> LocalAddresses { get; }
    public string PrimaryAddress => LocalAddresses.FirstOrDefault()?.Address.ToString() ?? "IP-Adresse dieses PCs";
    public string PrimaryAdapter => LocalAddresses.FirstOrDefault()?.Label ?? "";
    public IReadOnlyList<AdapterAddress> OtherAddresses => LocalAddresses.Skip(1).ToList();
    public bool HasOtherAddresses => LocalAddresses.Count > 1;
    /// <summary>Only VPN/virtual adapters found: the phone will most likely not reach any of them.</summary>
    public bool OnlyVirtualAddresses => LocalAddresses.Count > 0 && LocalAddresses.All(a => a.Kind == AdapterKind.Virtual);

    /// <summary>True when the user has never saved settings (first start → show setup).</summary>
    public bool IsFirstStart { get; private set; }

    public static IReadOnlyList<Option<SpectateMode>> SpectateModeOptions { get; } = new[]
    {
        new Option<SpectateMode>(SpectateMode.File, "Datei Spectate.json (beim Multiplayer-Flug)"),
        new Option<SpectateMode>(SpectateMode.Http, "HTTP-Server (Condor im Spectate!-Modus)"),
        new Option<SpectateMode>(SpectateMode.Off, "Aus"),
    };

    public static IReadOnlyList<Option<double>> RadarRangeOptions { get; } = new[]
    {
        new Option<double>(2, "2 km"), new Option<double>(5, "5 km"), new Option<double>(10, "10 km"),
        new Option<double>(25, "25 km"), new Option<double>(50, "50 km"),
    };

    [ObservableProperty] private string _forwardTargets;
    [ObservableProperty] private string _udpIniStatus = "";
    [ObservableProperty] private bool _udpIniReady;
    [ObservableProperty] private string _saveStatus = "";

    private AppSettings LoadSettings()
    {
        if (_isolated)
            return new AppSettings();
        try
        {
            IsFirstStart = !File.Exists(SettingsStore.DefaultPath);
            var s = SettingsStore.Load();
            if (IsFirstStart && CondorInstallation.Detect() is { } condor)
                s.Condor.InstallPath = condor;
            else if (IsFirstStart && XPlaneInstallation.IsInstalled())
                s.Simulator = SimulatorKind.XPlane;
            return s;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Einstellungen konnten nicht geladen werden, es werden Standardwerte verwendet.\n{ex.Message}",
                "Condor2NMEA", MessageBoxButton.OK, MessageBoxImage.Warning);
            return new AppSettings();
        }
    }

    public void SaveSettings()
    {
        Settings.Outputs = Outputs.Select(o => o.Settings).ToList();
        Settings.Udp.ForwardTargets = ForwardTargets
            .Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (!_isolated)
            SettingsStore.Save(Settings);
        IsFirstStart = false;
    }

    /// <summary>Refreshes all bindings to <see cref="Settings"/>.</summary>
    public void NotifySettingsChanged() => OnPropertyChanged(nameof(Settings));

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
            RefreshUdpIni();
            _ = CheckFirewall();
            SaveStatus = $"Gespeichert um {DateTime.Now:HH:mm:ss}" + (IsRunning ? " – Brücke neu gestartet." : ".");
        }
        catch (Exception ex)
        {
            SaveStatus = "Speichern fehlgeschlagen: " + ex.Message;
        }
    }

    [RelayCommand]
    private void AddOutput()
    {
        var used = Outputs.Select(o => o.Settings.Port).ToHashSet();
        var port = 4353;
        while (used.Contains(port)) port++;
        Outputs.Add(new OutputEditor(new OutputSettings { Name = $"Ausgang {Outputs.Count + 1}", Port = port }));
    }

    [RelayCommand]
    private void RemoveOutput(OutputEditor? output)
    {
        if (output is not null)
            Outputs.Remove(output);
    }

    [RelayCommand]
    private void BrowseCondor()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Condor-3-Ordner wählen" };
        if (Directory.Exists(Settings.Condor.InstallPath))
            dlg.InitialDirectory = Settings.Condor.InstallPath;
        if (dlg.ShowDialog() == true)
        {
            Settings.Condor.InstallPath = dlg.FolderName;
            NotifySettingsChanged();
            RefreshUdpIni();
        }
    }

    [RelayCommand]
    private void ConfigureUdpIni()
    {
        try
        {
            var ini = UdpIniFile.Load(Settings.Condor.InstallPath);
            ini.ApplyRecommended(Settings.Udp.Port);
            var backup = ini.Save();
            RefreshUdpIni();
            MessageBox.Show($"Die Condor-UDP-Ausgabe ist eingerichtet.\n\n{ini.Path}" +
                            (backup is null ? "" : $"\nSicherung: {backup}") +
                            "\n\nFalls Condor gerade läuft: Condor neu starten.",
                "UDP.ini", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (UnauthorizedAccessException)
        {
            MessageBox.Show("Keine Schreibrechte im Condor-Ordner. Condor2NMEA bitte einmal mit „Als Administrator ausführen“ starten.",
                "UDP.ini", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"UDP.ini konnte nicht geschrieben werden:\n{ex.Message}", "UDP.ini", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void RefreshUdpIni()
    {
        try
        {
            if (!Directory.Exists(Settings.Condor.InstallPath))
            {
                UdpIniReady = false;
                UdpIniStatus = $"Condor-Ordner „{Settings.Condor.InstallPath}“ nicht gefunden – bitte in den Einstellungen wählen.";
                return;
            }
            var ini = UdpIniFile.Load(Settings.Condor.InstallPath);
            UdpIniReady = ini.Exists && ini.Enabled && ini.Port == Settings.Udp.Port && ini.ExtendedData && ini.ExtendedData1;
            UdpIniStatus = !ini.Exists
                ? "UDP.ini existiert noch nicht."
                : !ini.Enabled
                    ? "Die UDP-Ausgabe von Condor ist ausgeschaltet."
                    : ini.Port != Settings.Udp.Port
                        ? $"Condor sendet an Port {ini.Port}, Condor2NMEA lauscht auf {Settings.Udp.Port}."
                        : UdpIniReady
                            ? $"Eingerichtet: Condor sendet alle {ini.SendIntervalMs} ms an {ini.Host}:{ini.Port}."
                            : "Aktiv, aber ohne erweiterte Daten (MacCready, Wasser, Klappen).";
        }
        catch (Exception ex)
        {
            UdpIniReady = false;
            UdpIniStatus = ex.Message;
        }
    }

    private static IReadOnlyList<AdapterAddress> GetLocalAddresses()
    {
        try
        {
            var found = new List<AdapterAddress>();
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up ||
                    n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var props = n.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                var kind = n.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => AdapterKind.Wlan,
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                        or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => AdapterKind.Ethernet,
                    _ => AdapterKind.Other,
                };
                foreach (var a in props.UnicastAddresses)
                    found.Add(new AdapterAddress(n.Name, n.Description, kind, hasGateway, a.Address));
            }
            return LocalAddressRanker.Rank(found);
        }
        catch (Exception)
        {
            return Array.Empty<AdapterAddress>();
        }
    }

    [RelayCommand]
    private static void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        try { Clipboard.SetText(text); } catch (Exception) { }
    }

    // ================================================================== engine

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartStopText), nameof(StartStopIcon))]
    private bool _isRunning;

    public string StartStopText => IsRunning ? "Stoppen" : "Starten";
    public SymbolRegular StartStopIcon => IsRunning ? SymbolRegular.Stop24 : SymbolRegular.Play24;

    [RelayCommand]
    private async Task StartStop()
    {
        if (IsRunning)
        {
            await StopEngine();
        }
        else
        {
            SaveSettings();
            StartEngine();
        }
    }

    public void StartEngine()
    {
        if (_engine is not null)
            return;
        _engine = new BridgeEngine(Settings, _replayFile);
        _engine.Monitor += e => _monitorQueue.Enqueue(e);
        try
        {
            _engine.Start();
        }
        catch (Exception ex)
        {
            _engine = null;
            MessageBox.Show(ex.Message, "Start fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        IsRunning = true;
        RebuildOutputCards();
        Refresh();
    }

    public async Task StopEngine()
    {
        var engine = _engine;
        _engine = null;
        IsRunning = false;
        if (engine is not null)
            await engine.StopAsync();
        Refresh();
    }

    /// <summary>Called after the COM port was created while Condor was already running.</summary>
    public void MarkPortCreated()
    {
        if (CondorInstallation.IsCondorRunning())
            _condorRunningBeforePort = true;
    }

    public async Task ShutdownAsync()
    {
        _timer.Stop();
        try { SaveSettings(); } catch (Exception) { }
        await StopEngine();
    }

    // ================================================================== dashboard

    public ObservableCollection<SourceCard> SourceCards { get; } = new();
    public ObservableCollection<OutputCard> OutputCards { get; } = new();
    public ObservableCollection<InstrumentTile> Instruments { get; }

    [ObservableProperty] private string _heroTitle = "";
    [ObservableProperty] private string _heroText = "";
    [ObservableProperty] private Brush _heroBrush = HealthBrushes.For(Health.Off);
    [ObservableProperty] private string _condorWarning = "";
    [ObservableProperty] private bool _hasCondorWarning;
    [ObservableProperty] private string _positionText = "";

    // setup state
    [ObservableProperty] private bool _condorDataReceived;
    [ObservableProperty] private bool _deviceConnected;
    [ObservableProperty] private bool _condorRunning;

    private void RebuildOutputCards()
    {
        OutputCards.Clear();
        foreach (var o in _engine?.Outputs ?? Array.Empty<Runtime.Outputs.NmeaOutput>())
            OutputCards.Add(new OutputCard(o.Settings.Name));
    }

    private void Refresh()
    {
        _tick++;
        // process list lookups are not free – every 2 s is enough
        if (_tick % 4 == 1)
        {
            CondorRunning = IsXPlane ? XPlaneInstallation.IsRunning() : CondorInstallation.IsCondorRunning();
            if (!CondorRunning)
                _condorRunningBeforePort = false;
        }

        DrainMonitor();
        var now = DateTime.UtcNow;
        var engine = _engine;
        var snap = engine?.State.Snapshot(now) ?? new FlightSnapshot { Taken = now };

        UpdateSources(engine, now);
        UpdateOutputs(engine, now);
        UpdateInstruments(engine, snap, now);
        UpdateTraffic(engine, snap, now);
        UpdateHero(engine, now);
        UpdateWizard(now);
    }

    private bool IsLocalXPlane => Settings.XPlane.Host.Trim().ToLowerInvariant() is "" or "127.0.0.1" or "localhost";

    private const string XPlaneNetworkHint = "In X-Plane unter Einstellungen › Netzwerk eingehende Verbindungen erlauben („Accept incoming connections“).";

    private void UpdateXPlaneSources(BridgeEngine? engine, DateTime now)
    {
        CondorWarning = NmeaWarning = "";
        HasCondorWarning = HasNmeaWarning = false;
        if (engine is null)
        {
            CondorDataReceived = false;
            foreach (var card in SourceCards)
                card.Set(Health.Off, "Gestoppt", "", "");
            return;
        }
        var s = engine.XPlaneInput.Snapshot(now);
        var source = engine.Sources.FirstOrDefault()?.Stats.Snapshot(now);
        CondorDataReceived = s.Age is { } age && age < TimeSpan.FromSeconds(5);
        if (CondorDataReceived)
            SourceCards[0].Set(Health.Good, "Empfängt Daten", $"{s.Count:N0} Nachrichten", $"{s.RateHz:0.#} Hz");
        else if (source?.State == ChannelState.Error)
            SourceCards[0].Set(Health.Error, "Fehler", source.Message, "");
        else
            SourceCards[0].Set(Health.Waiting, s.Age is null ? "Wartet" : "Keine Daten mehr",
                IsLocalXPlane && !CondorRunning ? "X-Plane läuft nicht." : XPlaneNetworkHint, "");

        var count = engine.Traffic.PilotCount;
        if (!Settings.XPlane.Traffic && engine.ReplayFile is null)
            SourceCards[1].Set(Health.Off, "Aus", "Verkehr ist in den Einstellungen ausgeschaltet", "");
        else if (count > 0 && CondorDataReceived)
            SourceCards[1].Set(Health.Good, "Empfängt Daten", count == 1 ? "1 Flugzeug" : $"{count} Flugzeuge", "");
        else
            SourceCards[1].Set(Health.Waiting, "Kein Verkehr", "Derzeit meldet X-Plane keine anderen Flugzeuge.", "");
    }

    private void UpdateSources(BridgeEngine? engine, DateTime now)
    {
        if (IsXPlane)
        {
            UpdateXPlaneSources(engine, now);
            return;
        }

        void Apply(SourceCard card, ChannelStats? stats, Func<Runtime.Sources.InputSource, bool> match, bool enabled, string disabledText,
            string errorHint, string waitingText)
        {
            if (engine is null)
            {
                card.Set(Health.Off, "Gestoppt", enabled ? "" : disabledText, "");
                return;
            }
            if (!enabled && engine.ReplayFile is null)
            {
                card.Set(Health.Off, "Aus", disabledText, "");
                return;
            }
            var s = stats!.Snapshot(now);
            var source = engine.Sources.FirstOrDefault(match);
            var sourceSnap = source?.Stats.Snapshot(now);
            var receiving = s.Age is { } age && age < TimeSpan.FromSeconds(5);
            var rate = receiving ? $"{s.RateHz:0.#} Hz" : "";
            if (receiving)
                card.Set(Health.Good, "Empfängt Daten", sourceSnap?.Message is { Length: > 0 } m && sourceSnap.State != ChannelState.Active ? m : $"{s.Count:N0} Nachrichten", rate);
            else if (sourceSnap?.State == ChannelState.Error)
                card.Set(Health.Error, "Fehler", $"{sourceSnap.Message} – {errorHint}", "");
            else if (s.Age is { } last)
                card.Set(Health.Waiting, "Keine Daten mehr", $"Letzte Nachricht {StatusTexts.Since(last)}. " + waitingText, "");
            else
                card.Set(Health.Waiting, "Wartet", CondorRunning ? waitingText : "Condor läuft nicht.", "");
        }

        var condorPort = ComPort.CondorPortName;
        Apply(SourceCards[0], engine?.NmeaInput, s => s is Runtime.Sources.SerialNmeaSource, Settings.Serial.Enabled, "NMEA-Eingang ist ausgeschaltet",
            "virtuellen Port in der Einrichtung, Schritt 2, prüfen",
            $"In Condor unter Setup › Options › NMEA output {condorPort} wählen.");
        Apply(SourceCards[1], engine?.UdpInput, s => s is Runtime.Sources.UdpSource, Settings.Udp.Enabled, "UDP-Eingang ist ausgeschaltet",
            "läuft ein zweites Condor2NMEA?",
            UdpIniReady ? "Kommt mit dem Start eines Flugs." : "UDP-Ausgabe in der Einrichtung, Schritt 3, einrichten.");
        Apply(SourceCards[2], engine?.SpectateInput, s => s is Runtime.Sources.SpectateFileSource or Runtime.Sources.SpectateHttpSource,
            Settings.Spectate.Mode != SpectateMode.Off, "Multiplayer-Verkehr ist ausgeschaltet",
            "Condor-Ordner in den Einstellungen prüfen",
            "Kommt nur bei Online-Flügen (Multiplayer).");

        var nmea = engine?.NmeaInput.Snapshot(now);
        var fresh = (TimeSpan? age) => age is { } a && a < TimeSpan.FromSeconds(5);
        var udpFresh = fresh(engine?.UdpInput.Snapshot(now).Age);
        CondorDataReceived = fresh(nmea?.Age) || udpFresh;

        var serial = engine?.Sources.FirstOrDefault(s => s is Runtime.Sources.SerialNmeaSource)?.Stats.Snapshot(now);
        CheckCondorOutputs(new BridgeEngineView(engine is not null, fresh(nmea?.Age), udpFresh, fresh(engine?.SpectateInput.Snapshot(now).Age),
            serial?.State == ChannelState.Error ? serial.Message : null), now);

        var warn = CondorRunning && _condorRunningBeforePort && !(nmea?.Count > 0);
        CondorWarning = warn
            ? "Condor lief schon, bevor der virtuelle COM-Port angelegt wurde. Bitte Condor neu starten, damit der Port in der Liste erscheint."
            : "";
        HasCondorWarning = warn;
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
            var o = engine.Outputs[i];
            var card = OutputCards[i];
            var snap = o.Stats.Snapshot(now);
            var clients = o.ClientCount;
            connected |= clients > 0;
            var profile = OutputEditor.PresetOptions.FirstOrDefault(p => p.Value == o.Settings.Preset)?.Label ?? "";
            card.Port = o.Settings.Port.ToString(CultureInfo.InvariantCulture);
            if (clients > 0 || snap.State == ChannelState.Error)
                card.WaitingSince = null;
            else
                card.WaitingSince ??= now;
            var waiting = card.WaitingSince is { } since ? now - since : TimeSpan.Zero;
            var problem = "";
            switch (o.Settings.Kind)
            {
                case OutputKind.TcpServer:
                    card.Host = PrimaryAddress;
                    card.Address = $"{PrimaryAddress} : {o.Settings.Port}";
                    card.State = snap.State == ChannelState.Error ? snap.Message
                        : clients == 0 ? (waiting > TimeSpan.FromSeconds(60) ? $"Wartet auf Verbindung ({StatusTexts.Since(waiting)})" : "Wartet auf Verbindung")
                        : clients == 1 ? "1 Gerät verbunden" : $"{clients} Geräte verbunden";
                    card.Instruction = $"Im Flugcomputer als „TCP-Client“ mit {PrimaryAddress}, Port {o.Settings.Port} verbinden.";
                    if (snap.State == ChannelState.Error)
                        problem = $"Port {o.Settings.Port} ist belegt oder gesperrt. Läuft Condor2NMEA ein zweites Mal?";
                    else if (clients == 0 && CondorDataReceived && waiting > TimeSpan.FromMinutes(2))
                        problem = FirewallBlocks
                            ? "Kein Gerät erreicht den PC – die Windows-Firewall lässt die Verbindung noch nicht zu."
                            : OnlyVirtualAddresses
                                ? "Kein Gerät erreicht den PC – es gibt nur VPN-Adressen (z. B. Hamachi)."
                                : "Kein Gerät verbunden. Häufige Ursachen: andere IP-Adresse, anderer Port, Gast-WLAN.";
                    break;
                case OutputKind.TcpClient:
                    card.Host = o.Settings.Host;
                    card.Address = $"→ {o.Settings.Host} : {o.Settings.Port}";
                    card.State = clients > 0 ? "Verbunden" : "Verbinde … (" + o.Connections.Split('–').Last().Trim() + ")";
                    card.Instruction = $"Im Flugcomputer einen „TCP-Port“ {o.Settings.Port} öffnen (Server).";
                    if (clients == 0 && waiting > TimeSpan.FromMinutes(2))
                        problem = $"{o.Settings.Host} antwortet nicht. Ist im Flugcomputer ein TCP-Port {o.Settings.Port} geöffnet?";
                    break;
                default:
                    card.Host = o.Settings.Host;
                    card.Address = $"→ {o.Settings.Host} : {o.Settings.Port} (UDP)";
                    card.State = snap.State == ChannelState.Error ? snap.Message : "Sendet";
                    card.Instruction = $"Im Flugcomputer einen „UDP-Port“ {o.Settings.Port} öffnen.";
                    break;
            }
            card.Instruction += "  Profil: " + profile;
            card.Problem = problem;
            card.StatusBrush = HealthBrushes.For(snap.State == ChannelState.Error ? Health.Error
                : clients != 0 || o.Settings.Kind == OutputKind.Udp ? Health.Good : Health.Waiting);
        }
        DeviceConnected = connected;
    }

    private void UpdateInstruments(BridgeEngine? engine, FlightSnapshot s, DateTime now)
    {
        string F(double? v, string fmt) => v is { } x ? x.ToString(fmt, CultureInfo.CurrentCulture) : "–";
        Instruments[0].Value = F(s.BaroAltitude ?? s.GpsAltitude, "N0");
        Instruments[1].Value = F(s.TrueAirspeed * 3.6, "0");
        Instruments[2].Value = F(s.TeVario, "+0.0;-0.0;0.0");
        Instruments[3].Value = F(s.NettoVario, "+0.0;-0.0;0.0");
        Instruments[4].Value = s.WindDirection is { } wd && s.WindSpeed is { } ws ? $"{wd:0}° / {ws * 3.6:0}" : "–";
        Instruments[4].Unit = s.WindDirection is null ? "" : "km/h";
        Instruments[5].Value = F(s.GroundSpeed * 3.6, "0");
        Instruments[6].Value = F(s.MacCready, "0.0");
        Instruments[7].Value = engine is null ? "–" : engine.Traffic.GetTargets(now, s).Count.ToString(CultureInfo.CurrentCulture);
        PositionText = s.Position is { } p
            ? $"{Math.Abs(p.Latitude):0.0000}° {(p.Latitude >= 0 ? "N" : "S")}  {Math.Abs(p.Longitude):0.0000}° {(p.Longitude >= 0 ? "E" : "W")}" +
              (s.TimeOfDay is { } t ? $"   ·   Sim-Zeit {t:hh\\:mm\\:ss}" : "") +
              (s.PositionSource == DataSource.Spectate ? "   ·   Position aus Spectate (kein NMEA)" : "")
            : "Keine Position";
    }

    [ObservableProperty] private string _heroActionText = "";
    [ObservableProperty] private bool _hasHeroAction;
    [ObservableProperty] private int _heroActionStep;
    /// <summary>Overall state for the notification area icon.</summary>
    [ObservableProperty] private Health _overallHealth = Health.Off;
    private DateTime? _noDeviceSince;

    [RelayCommand]
    private void HeroAction() => OpenSetupAt(HeroActionStep);

    private void SetHero(Health health, string title, string text, string action = "", int step = 0)
    {
        HeroTitle = title;
        HeroText = text;
        HeroBrush = HealthBrushes.For(health);
        OverallHealth = health;
        HeroActionText = action;
        HeroActionStep = step;
        HasHeroAction = action.Length > 0;
    }

    private void UpdateHero(BridgeEngine? engine, DateTime now)
    {
        _noDeviceSince = engine is not null && CondorDataReceived && !DeviceConnected ? _noDeviceSince ?? now : null;
        if (engine is null)
        {
            SetHero(Health.Off, "Gestoppt",
                "Die Brücke ist angehalten. Mit „Starten“ beginnt Condor2NMEA, Daten zu empfangen und weiterzugeben.");
            return;
        }
        if (!CondorDataReceived)
        {
            if (IsXPlane && IsLocalXPlane && !CondorRunning)
                SetHero(Health.Waiting, "Warte auf X-Plane", "X-Plane läuft nicht. Starte X-Plane und einen Flug – die Daten erscheinen dann automatisch.");
            else if (IsXPlane)
                SetHero(Health.Waiting, "X-Plane antwortet nicht",
                    $"Ist ein Flug geladen? Falls ja: {XPlaneNetworkHint} Condor2NMEA fragt {Settings.XPlane.Host}, Port {Settings.XPlane.Port}.",
                    "X-Plane-Einstellungen prüfen", 4);
            else if (Settings.Serial.Enabled && !ComPort.IsUsable)
                SetHero(Health.Error, "com0com fehlt",
                    "Ohne den Treiber com0com gibt es keinen virtuellen COM-Port für Condor. Die Einrichtung installiert ihn mit einem Klick.",
                    "Einrichtung öffnen", 1);
            else if (Settings.Serial.Enabled && !ComPort.PortReady)
                SetHero(Health.Error, "Virtueller COM-Port fehlt",
                    "Condor braucht einen COM-Port, über den es NMEA ausgeben kann. Die Einrichtung legt ihn an.",
                    "Port einrichten", 2);
            else if (!CondorRunning)
                SetHero(Health.Waiting, "Warte auf Condor", "Condor läuft nicht. Starte Condor und einen Flug – die Daten erscheinen dann automatisch.");
            else
                SetHero(Health.Waiting, "Condor läuft, sendet aber nichts",
                    $"Ist ein Flug gestartet? Falls ja: In Condor unter Setup › Options › NMEA output {ComPort.CondorPortName} wählen " +
                    (UdpIniReady ? "und Condor neu starten." : "und die UDP-Ausgabe einrichten."),
                    "Condor-Ausgaben prüfen", 3);
            return;
        }
        if (!DeviceConnected)
        {
            var waited = _noDeviceSince is { } since ? now - since : TimeSpan.Zero;
            if (waited > TimeSpan.FromMinutes(2) || FirewallBlocks)
                SetHero(Health.Waiting, "Kein Flugcomputer verbunden",
                    (waited > TimeSpan.FromMinutes(2) ? $"{SimulatorName} sendet, aber {StatusTexts.Since(waited)} hat sich kein Gerät verbunden. " : $"{SimulatorName} sendet. ") +
                    (FirewallBlocks ? "Die Windows-Firewall lässt Verbindungen von Handy oder Tablet noch nicht zu."
                        : "Häufige Ursachen: falsche IP-Adresse, anderer Port, Gast-WLAN."),
                    FirewallBlocks ? "Firewall freigeben" : "Verbindung prüfen", 5);
            else
                SetHero(Health.Waiting, "Daten kommen an",
                    $"{SimulatorName} sendet. Jetzt den Flugcomputer verbinden: IP-Adresse {PrimaryAddress}, Port siehe Ausgänge unten.");
            return;
        }
        if (HasNmeaWarning)
        {
            SetHero(Health.Waiting, "Verbunden, aber ohne NMEA aus Condor", NmeaWarning, "Condor-Ausgaben prüfen", 3);
            return;
        }
        SetHero(Health.Good, "Alles verbunden", $"Daten aus {SimulatorName} werden empfangen und an den Flugcomputer weitergegeben. Guten Flug!");
    }

    // ================================================================== traffic

    public ObservableCollection<TrafficRow> Traffic { get; } = new();
    [ObservableProperty] private IReadOnlyList<RadarTarget> _radarTargets = Array.Empty<RadarTarget>();
    [ObservableProperty] private double _radarRangeKm = 10;
    [ObservableProperty] private string _trafficInfo = "Brücke ist gestoppt.";
    [ObservableProperty] private bool _hasTraffic;
    [ObservableProperty] private string _collisionText = "";
    [ObservableProperty] private bool _hasCollisionWarning;

    /// <summary>Choices for the own glider: "automatic" plus every pilot in the session.</summary>
    public ObservableCollection<Option<string>> OwnShipOptions { get; } = new() { new Option<string>("", AutoOwnShipLabel) };
    private const string AutoOwnShipLabel = "Automatisch erkennen";
    private string _ownShipOptionsKey = "";
    private bool _rebuildingOwnShipOptions;

    /// <summary>
    /// Own glider chosen by the user ("" = automatic). Takes effect immediately and is saved; the same value as
    /// „Eigene Wettbewerbskennung“ in the settings.
    /// </summary>
    public string SelectedOwnShip
    {
        get => Settings.Spectate.OwnCn;
        set
        {
            if (_rebuildingOwnShipOptions || value is null || value == Settings.Spectate.OwnCn)
                return;
            Settings.Spectate.OwnCn = value;
            if (_engine is not null)
                _engine.Traffic.OwnCn = value;
            try { SaveSettings(); } catch (Exception) { /* keeps working, saved on exit */ }
            OnPropertyChanged();
            NotifySettingsChanged();
            Refresh();
        }
    }

    private void UpdateOwnShipOptions(BridgeEngine? engine)
    {
        var pilots = engine?.Traffic.Pilots ?? Array.Empty<Core.Parsing.SpectatePilot>();
        var options = new List<Option<string>> { new("", AutoOwnShipLabel) };
        foreach (var p in pilots.OrderBy(p => p.Cn, StringComparer.OrdinalIgnoreCase))
        {
            var key = Core.Traffic.TrafficTracker.SelectionKey(p);
            if (key.Length == 0 || options.Any(o => o.Value == key))
                continue;
            var label = string.Join("  ·  ", new[] { p.Cn.Length > 0 ? p.Cn : p.Registration, p.PilotName, p.Plane }
                .Where(x => !string.IsNullOrWhiteSpace(x)));
            options.Add(new Option<string>(key, label));
        }
        // keep a manual choice visible even when that pilot is not (yet) in the session
        var chosen = Settings.Spectate.OwnCn;
        if (chosen.Length > 0 && options.All(o => !string.Equals(o.Value, chosen, StringComparison.OrdinalIgnoreCase)))
            options.Add(new Option<string>(chosen, $"{chosen}  ·  derzeit nicht im Rennen"));

        var signature = string.Join("|", options.Select(o => o.Value + "=" + o.Label));
        if (signature == _ownShipOptionsKey)
            return;
        _ownShipOptionsKey = signature;
        _rebuildingOwnShipOptions = true;
        try
        {
            OwnShipOptions.Clear();
            foreach (var o in options)
                OwnShipOptions.Add(o);
        }
        finally
        {
            _rebuildingOwnShipOptions = false;
        }
        OnPropertyChanged(nameof(SelectedOwnShip));
    }

    /// <summary>
    /// Compares the own altitude from Condor's NMEA with the own glider's Spectate altitude. A large difference means
    /// the wrong pilot is taken as own glider.
    /// </summary>
    private static string OwnAltitudeCheck(Core.Parsing.SpectatePilot own, FlightSnapshot snap)
    {
        var nmea = snap.PositionSource.IsLive() ? snap.GpsAltitude ?? snap.BaroAltitude : null;
        if (nmea is not { } n || own.Altitude is not { } sp)
            return "";
        var text = $" · Höhe Condor {n.ToString("N0", CultureInfo.CurrentCulture)} m, Spectate {sp.ToString("N0", CultureInfo.CurrentCulture)} m";
        return Math.Abs(n - sp) > 150 ? text + " – passt nicht, ist das wirklich dein Flugzeug?" : text;
    }

    private void UpdateTraffic(BridgeEngine? engine, FlightSnapshot snap, DateTime now)
    {
        UpdateOwnShipOptions(engine);
        if (engine is null)
        {
            Traffic.Clear();
            RadarTargets = Array.Empty<RadarTarget>();
            HasTraffic = false;
            TrafficInfo = "Brücke ist gestoppt.";
            return;
        }
        var targets = engine.Traffic.GetTargets(now, snap);
        var live = snap.PositionSource.IsLive() ? snap.Position : null;
        var own = engine.Traffic.CurrentOwnShip(live, snap.BaroAltitude ?? snap.GpsAltitude);
        var manual = Settings.Spectate.OwnCn.Length > 0;
        TrafficInfo = IsXPlane
            ? engine.Traffic.PilotCount switch { 0 => "X-Plane meldet keine anderen Flugzeuge.", 1 => "1 Flugzeug aus X-Plane", var n => $"{n} Flugzeuge aus X-Plane" }
            : engine.Traffic.PilotCount == 0
            ? "Keine Multiplayer-Daten. Verkehr erscheint, sobald ein Online-Flug läuft."
            : $"{engine.Traffic.PilotCount} Piloten im Rennen · " + (own is null
                ? manual ? "das gewählte eigene Flugzeug ist nicht im Rennen" : "eigenes Flugzeug nicht erkannt – bitte oben auswählen"
                : $"eigenes Flugzeug: {own.DisplayName} {own.PilotName} ({(manual ? "manuell gewählt" : "automatisch erkannt")})" +
                  OwnAltitudeCheck(own, snap));
        HasTraffic = targets.Count > 0;
        var alarms = engine.CurrentAlarms;
        RadarTargets = targets.Select(t => new RadarTarget(t.RelativeNorth, t.RelativeEast, t.RelativeVertical,
            t.Pilot.DisplayName, t.Pilot.Heading, alarms.GetValueOrDefault(t.HexId))).ToList();
        var worst = alarms.Count == 0 ? 0 : alarms.Values.Max();
        CollisionText = worst == 0 ? "" : $"FLARM-Warnung Stufe {worst}: {string.Join(", ", targets.Where(t => alarms.GetValueOrDefault(t.HexId) == worst).Select(t => t.Pilot.DisplayName))}";
        HasCollisionWarning = worst > 0;
        string F(double v, string f) => v.ToString(f, CultureInfo.CurrentCulture);
        Replace(Traffic, targets.Select(t => new TrafficRow(
            t.Pilot.DisplayName, t.Pilot.PilotName, t.Pilot.Plane,
            F(t.Distance / 1000, "0.0") + " km", F(t.Bearing, "0") + "°", F(t.RelativeVertical, "+0;-0;0") + " m",
            t.Altitude is { } alt ? F(alt, "N0") + " m" : "",
            t.Pilot.Speed is { } sp ? F(sp * 3.6, "0") + " km/h" : "", t.Pilot.Vario is { } v ? F(v, "+0.0;-0.0;0.0") + " m/s" : "",
            t.Pilot.PlayerStatus, alarms.GetValueOrDefault(t.HexId) is var lvl and > 0 ? $"⚠ {lvl}" : "")));
    }

    // ================================================================== monitor

    public ObservableCollection<MonitorRow> Monitor { get; } = new();
    [ObservableProperty] private bool _monitorPaused;
    [ObservableProperty] private bool _monitorShowIn = true;
    [ObservableProperty] private bool _monitorShowOut = true;
    [ObservableProperty] private bool _monitorShowInfo = true;
    [ObservableProperty] private string _monitorFilter = "";

    /// <summary>Raised after new monitor lines were appended (for auto scroll).</summary>
    public event Action? MonitorAppended;

    [RelayCommand]
    private void ClearMonitor() => Monitor.Clear();

    private void DrainMonitor()
    {
        var added = 0;
        while (_monitorQueue.TryDequeue(out var e))
        {
            if (MonitorPaused || added > 400)
                continue;
            var show = e.Direction switch
            {
                MonitorDirection.In => MonitorShowIn,
                MonitorDirection.Out => MonitorShowOut,
                _ => MonitorShowInfo,
            };
            if (!show)
                continue;
            if (MonitorFilter.Length > 0 &&
                !e.Text.Contains(MonitorFilter, StringComparison.OrdinalIgnoreCase) &&
                !e.Channel.Contains(MonitorFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            var (dir, health) = e.Direction switch
            {
                MonitorDirection.In => ("EIN", Health.Good),
                MonitorDirection.Out => ("AUS", Health.Off),
                MonitorDirection.Error => ("FEHLER", Health.Error),
                _ => ("INFO", Health.Waiting),
            };
            Monitor.Add(new MonitorRow(e.Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), dir, e.Channel, e.Text,
                HealthBrushes.For(health)));
            added++;
        }
        while (Monitor.Count > MaxMonitorLines)
            Monitor.RemoveAt(0);
        if (added > 0)
            MonitorAppended?.Invoke();
    }

    // ================================================================== helpers

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        var list = items.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            if (i < target.Count)
            {
                if (!Equals(target[i], list[i]))
                    target[i] = list[i];
            }
            else
            {
                target.Add(list[i]);
            }
        }
        while (target.Count > list.Count)
            target.RemoveAt(target.Count - 1);
    }
}
