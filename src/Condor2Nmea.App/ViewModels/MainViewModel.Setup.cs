using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Condor2Nmea.Core.Config;
using Condor2Nmea.Core.Setup;
using Condor2Nmea.Runtime.Network;
using Condor2Nmea.Runtime.Updates;

namespace Condor2Nmea.App.ViewModels;

/// <summary>Pages the view model can ask the window to show.</summary>
public enum AppPage { Overview, Setup }

/// <summary>One entry of the step strip at the top of the setup assistant.</summary>
public sealed partial class WizardStep : ObservableObject
{
    public WizardStep(int number, string title, int displayNumber = 0)
    {
        Number = number;
        Title = title;
        DisplayNumber = displayNumber > 0 ? displayNumber : number;
    }

    public int Number { get; }
    /// <summary>Position in the strip; differs from <see cref="Number"/> when the simulator needs fewer steps.</summary>
    public int DisplayNumber { get; }
    public string Title { get; }
    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private bool _isCurrent;
}

/// <summary>Setup assistant, firewall, update hint and plausibility checks of the Condor outputs.</summary>
public sealed partial class MainViewModel
{
    /// <summary>The view model wants the window to show a page.</summary>
    public event Action<AppPage>? NavigateRequested;

    // ================================================================== assistant

    public ObservableCollection<WizardStep> WizardSteps { get; } = new();

    private void RebuildWizardSteps()
    {
        WizardSteps.Clear();
        foreach (var s in IsXPlane
                     ? new WizardStep[] { new(4, "X-Plane", 1), new(5, "Flugcomputer", 2) }
                     : new WizardStep[] { new(1, "Treiber"), new(2, "COM-Port"), new(3, "Condor"), new(4, "Fliegen"), new(5, "Flugcomputer") })
            WizardSteps.Add(s);
    }

    private int FirstStep => IsXPlane ? SetupProgress.FirstXPlaneStep : 1;
    public int DeviceStepNumber => IsXPlane ? 2 : 5;
    public string SetupSubtitle => IsXPlane
        ? "Zwei Schritte, dann fliegt X-Plane mit deinem Flugcomputer. Treiber, COM-Port und Plugin sind nicht nötig."
        : "Fünf Schritte, dann fliegt Condor mit deinem Flugcomputer. Erledigte Schritte erkennt die Einrichtung selbst und springt weiter.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Step1Visible), nameof(Step2Visible), nameof(Step3Visible), nameof(Step4Visible),
        nameof(XPlaneStepVisible), nameof(Step5Visible), nameof(CanGoBack), nameof(NextButtonText), nameof(CurrentStepDone))]
    private int _currentStep = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Step1Visible), nameof(Step2Visible), nameof(Step3Visible), nameof(Step4Visible),
        nameof(XPlaneStepVisible), nameof(Step5Visible), nameof(ShowWizardNavigation))]
    private bool _showAllSteps;

    public bool Step1Visible => IsCondor && (ShowAllSteps || CurrentStep == 1);
    public bool Step2Visible => IsCondor && (ShowAllSteps || CurrentStep == 2);
    public bool Step3Visible => IsCondor && (ShowAllSteps || CurrentStep == 3);
    public bool Step4Visible => IsCondor && (ShowAllSteps || CurrentStep == 4);
    /// <summary>Replaces step 4 for X-Plane.</summary>
    public bool XPlaneStepVisible => IsXPlane && (ShowAllSteps || CurrentStep == 4);
    public bool Step5Visible => ShowAllSteps || CurrentStep == 5;
    public bool ShowWizardNavigation => !ShowAllSteps;
    public bool CanGoBack => CurrentStep > FirstStep;

    public SetupProgress Progress => IsXPlane
        ? SetupProgress.ForXPlane(CondorDataReceived, DeviceConnected)
        : new(ComPort.IsUsable, ComPort.PortReady, UdpIniReady, CondorDataReceived, DeviceConnected);
    public bool CurrentStepDone => Progress.IsDone(CurrentStep);
    public string NextButtonText => CurrentStep == SetupProgress.StepCount ? "Fertig – zur Übersicht" : CurrentStepDone ? "Weiter" : "Überspringen";

    /// <summary>Driver, port and Condor outputs set up and a flight computer was connected once: start on the overview.</summary>
    public bool SetupComplete => IsXPlane
        ? Settings.Ui.DeviceEverConnected
        : SetupProgress.IsComplete(ComPort.IsUsable, ComPort.PortReady, UdpIniReady, Settings.Ui.DeviceEverConnected);

    private bool _lastCurrentStepDone;
    private DateTime? _autoAdvanceAt;

    [RelayCommand]
    private void NextStep()
    {
        _autoAdvanceAt = null;
        if (CurrentStep >= SetupProgress.StepCount)
            NavigateRequested?.Invoke(AppPage.Overview);
        else
            CurrentStep = Progress.NextStep(CurrentStep);
    }

    [RelayCommand]
    private void PreviousStep()
    {
        _autoAdvanceAt = null;
        CurrentStep = Math.Max(FirstStep, CurrentStep - 1);
    }

    /// <summary>XAML passes "5" as text, bindings pass numbers.</summary>
    private static int StepOf(object? parameter) =>
        parameter switch
        {
            int i => i,
            string t when int.TryParse(t, out var n) => n,
            _ => 0,
        };

    [RelayCommand]
    private void GoToStep(object? parameter) => ShowStep(StepOf(parameter));

    private void ShowStep(int step)
    {
        _autoAdvanceAt = null;
        ShowAllSteps = false;
        CurrentStep = Math.Clamp(step, FirstStep, SetupProgress.StepCount);
        _stepRequested = true;
    }

    /// <summary>A step was chosen explicitly; showing the setup page keeps it instead of jumping to the first open step.</summary>
    private bool _stepRequested;

    /// <summary>Opens the setup page at <paramref name="step"/> (0 = first open step).</summary>
    [RelayCommand]
    private void OpenSetup(object? parameter) => OpenSetupAt(StepOf(parameter));

    private void OpenSetupAt(int step)
    {
        ShowStep(step <= 0 ? Progress.FirstOpenStep() : step);
        NavigateRequested?.Invoke(AppPage.Setup);
    }

    /// <summary>Called when the setup page is shown: continue at the first step that is not done.</summary>
    public void EnterSetup()
    {
        if (!_stepRequested)
            CurrentStep = Progress.FirstOpenStep();
        _stepRequested = false;
        _lastCurrentStepDone = CurrentStepDone;
        _autoAdvanceAt = null;
    }

    private void UpdateWizard(DateTime now)
    {
        var p = Progress;
        foreach (var s in WizardSteps)
        {
            s.IsDone = p.IsDone(s.Number);
            s.IsCurrent = s.Number == CurrentStep && !ShowAllSteps;
        }
        OnPropertyChanged(nameof(CurrentStepDone));
        OnPropertyChanged(nameof(NextButtonText));

        // a step that turns green while it is shown leads on to the next open step after a short moment
        var done = p.IsDone(CurrentStep);
        if (done && !_lastCurrentStepDone && CurrentStep < SetupProgress.StepCount && !ShowAllSteps)
            _autoAdvanceAt = now.AddSeconds(1.5);
        if (!done)
            _autoAdvanceAt = null;
        _lastCurrentStepDone = done;
        if (_autoAdvanceAt is { } at && now >= at)
        {
            _autoAdvanceAt = null;
            CurrentStep = p.NextStep(CurrentStep);
            _lastCurrentStepDone = p.IsDone(CurrentStep);
        }

        if (DeviceConnected && !Settings.Ui.DeviceEverConnected && !_isolated)
        {
            Settings.Ui.DeviceEverConnected = true;
            try { SettingsStore.Save(Settings); } catch (Exception) { /* saved on exit */ }
        }
    }

    // ================================================================== firewall

    [ObservableProperty] private string _firewallText = "Firewall wird geprüft …";
    [ObservableProperty] private bool _firewallOk;
    [ObservableProperty] private bool _firewallChecked;
    [ObservableProperty] private bool _firewallBusy;

    /// <summary>Firewall checked and it blocks at least one TCP output.</summary>
    public bool FirewallBlocks => FirewallChecked && !FirewallOk;

    private IReadOnlyList<int> TcpServerPorts =>
        Settings.Outputs.Where(o => o.Enabled && o.Kind == OutputKind.TcpServer).Select(o => o.Port).Distinct().ToList();

    [RelayCommand]
    private async Task CheckFirewall()
    {
        if (_isolated)
        {
            FirewallText = "Firewall wird im Testmodus nicht geprüft.";
            return;
        }
        FirewallBusy = true;
        try
        {
            ApplyFirewall(await FirewallManager.CheckAsync());
        }
        finally
        {
            FirewallBusy = false;
        }
    }

    [RelayCommand]
    private async Task FixFirewall()
    {
        FirewallBusy = true;
        try
        {
            await FirewallManager.FixAsync(TcpServerPorts);
            ApplyFirewall(await FirewallManager.CheckAsync());
        }
        catch (OperationCanceledException)
        {
            FirewallText = "Die Administrator-Abfrage wurde abgebrochen – die Firewall ist unverändert.";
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

    private void ApplyFirewall(FirewallStatus? status)
    {
        var ports = TcpServerPorts;
        FirewallChecked = status is not null;
        if (status is null)
        {
            FirewallOk = false;
            FirewallChecked = false;
            FirewallText = "Die Windows-Firewall konnte nicht abgefragt werden. „Firewall freigeben“ legt die Regel trotzdem an.";
            OnPropertyChanged(nameof(FirewallBlocks));
            return;
        }
        FirewallOk = status.Allows(ports);
        var profile = LocalAddresses.FirstOrDefault() is { } a ? status.ProfileOf(a.AdapterName) : null;
        var publicHint = profile is { IsPublic: true }
            ? $" Das Netzwerk „{profile.InterfaceAlias}“ ist in Windows als „Öffentlich“ eingestuft; dort blockt Windows eingehende Verbindungen besonders streng."
            : "";
        var missing = status.MissingPorts(ports);
        FirewallText = FirewallOk
            ? $"Firewall: Port {string.Join(" und ", ports)} ist für Geräte im Netzwerk freigegeben."
            : status.BlockRules > 0
                ? "Firewall: Windows sperrt Condor2NMEA für eingehende Verbindungen (vermutlich wurde die erste Windows-Abfrage abgelehnt)." + publicHint
                : $"Firewall: Port {string.Join(" und ", missing)} ist noch nicht freigegeben – Handy oder Tablet erreichen den PC dann nicht." + publicHint;
        OnPropertyChanged(nameof(FirewallBlocks));
    }

    // ================================================================== updates

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateText))]
    private ReleaseInfo? _availableUpdate;

    public bool HasUpdate => AvailableUpdate is not null;
    public string UpdateText => AvailableUpdate is { } u
        ? $"{u.Name} ist verfügbar – du verwendest Version {UpdateChecker.CurrentVersionText}."
        : "";
    public string VersionText => "Version " + UpdateChecker.CurrentVersionText;

    private async Task CheckForUpdatesAsync()
    {
        if (_isolated || !Settings.Ui.CheckForUpdates)
            return;
        AvailableUpdate = await UpdateChecker.CheckAsync();
    }

    [RelayCommand]
    private void OpenUpdate() => OpenUrl(AvailableUpdate?.Url ?? UpdateChecker.ReleasesPage);

    [RelayCommand]
    private void DismissUpdate() => AvailableUpdate = null;

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { /* no browser */ }
    }

    // ================================================================== Condor outputs

    /// <summary>Condor flies (UDP or multiplayer data arrive), but no NMEA comes in on the virtual port.</summary>
    [ObservableProperty] private string _nmeaWarning = "";
    [ObservableProperty] private bool _hasNmeaWarning;
    private DateTime? _flyingWithoutNmeaSince;

    private void CheckCondorOutputs(BridgeEngineView view, DateTime now)
    {
        if (IsXPlane || !view.Running || !Settings.Serial.Enabled || view.NmeaFresh || !(view.UdpFresh || (view.SpectateFresh && CondorRunning)))
        {
            _flyingWithoutNmeaSince = null;
            HasNmeaWarning = false;
            return;
        }
        _flyingWithoutNmeaSince ??= now;
        if (now - _flyingWithoutNmeaSince < TimeSpan.FromSeconds(10))
            return;
        var port = ComPort.CondorPortName;
        NmeaWarning = view.NmeaError is { Length: > 0 } err
            ? $"Condor fliegt, aber Condor2NMEA kann {Settings.Serial.PortName} nicht öffnen ({err}). Den virtuellen Port in der Einrichtung, Schritt 2, prüfen."
            : $"Condor fliegt, aber auf {port} kommt kein NMEA an. In Condor unter Setup › Options › NMEA output „Enable“ wählen und {port} einstellen. " +
              "Ohne NMEA fehlen Position und Höhe in voller Rate.";
        HasNmeaWarning = true;
    }

    /// <summary>What the checks need to know about the running bridge.</summary>
    private readonly record struct BridgeEngineView(bool Running, bool NmeaFresh, bool UdpFresh, bool SpectateFresh, string? NmeaError);
}
