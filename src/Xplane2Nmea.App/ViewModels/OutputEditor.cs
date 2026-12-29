using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Condor2Nmea.Core.Config;

namespace Xplane2Nmea.App.ViewModels;

/// <summary>Editable wrapper around <see cref="OutputSettings"/> with change notification.</summary>
public sealed class OutputEditor : ObservableObject
{
    public OutputEditor(OutputSettings settings) => Settings = settings;

    public OutputSettings Settings { get; }

    public static IReadOnlyList<Option<OutputKind>> KindOptions { get; } = new[]
    {
        new Option<OutputKind>(OutputKind.TcpServer, "TCP-Server – das Gerät verbindet sich mit diesem Computer"),
        new Option<OutputKind>(OutputKind.TcpClient, "TCP-Client – dieser Computer verbindet sich mit dem Gerät"),
        new Option<OutputKind>(OutputKind.Udp, "UDP – Daten an eine Adresse senden"),
    };

    public static IReadOnlyList<Option<ProfilePreset>> PresetOptions { get; } = new[]
    {
        new Option<ProfilePreset>(ProfilePreset.XCSoarCondor3, "XCSoar / LK8000 – GPS, Vario, Wind und Verkehr"),
        new Option<ProfilePreset>(ProfilePreset.Cloudbase, "Cloudbase – alles inkl. Lage, Klappen und Ballast ($PCBC)"),
        new Option<ProfilePreset>(ProfilePreset.OpenVario, "OpenVario – zweites XCSoar-Gerät für Vario und G-Last"),
        new Option<ProfilePreset>(ProfilePreset.FlarmOnly, "Nur FLARM-Verkehr"),
        new Option<ProfilePreset>(ProfilePreset.Custom, "Benutzerdefiniert"),
    };

    public string Name { get => Settings.Name; set { Settings.Name = value ?? ""; OnPropertyChanged(); } }
    public bool Enabled { get => Settings.Enabled; set { Settings.Enabled = value; OnPropertyChanged(); } }

    public Option<OutputKind> Kind
    {
        get => KindOptions.First(o => o.Value == Settings.Kind);
        set
        {
            if (value is null)
                return;
            Settings.Kind = value.Value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NeedsHost));
        }
    }

    public bool NeedsHost => Settings.Kind != OutputKind.TcpServer;
    public string Host { get => Settings.Host; set { Settings.Host = (value ?? "").Trim(); OnPropertyChanged(); } }

    public string Port
    {
        get => Settings.Port.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, out var p) && p is > 0 and < 65536)
                Settings.Port = p;
            OnPropertyChanged();
        }
    }

    public Option<ProfilePreset> Preset
    {
        // the "raw" presets belong to Condor's own NMEA, here they send the same as the first one
        get => PresetOptions.FirstOrDefault(o => o.Value == Settings.Preset) ?? PresetOptions[0];
        set
        {
            if (value is null)
                return;
            if (value.Value == ProfilePreset.Custom && Settings.Preset != ProfilePreset.Custom)
                Settings.Profile = Settings.EffectiveProfile; // start from the previous preset
            Settings.Preset = value.Value;
            OnPropertyChanged(string.Empty);
        }
    }

    public bool IsCustom => Settings.Preset == ProfilePreset.Custom;

    public bool Gps { get => Settings.Profile.Gps; set { Settings.Profile.Gps = value; OnPropertyChanged(); } }
    public bool Lxwp0 { get => Settings.Profile.Lxwp0; set { Settings.Profile.Lxwp0 = value; OnPropertyChanged(); } }
    public bool OpenVario { get => Settings.Profile.OpenVario; set { Settings.Profile.OpenVario = value; OnPropertyChanged(); } }
    public bool Flarm { get => Settings.Profile.Flarm; set { Settings.Profile.Flarm = value; OnPropertyChanged(); } }
    public bool FlarmNames { get => Settings.Profile.FlarmNames; set { Settings.Profile.FlarmNames = value; OnPropertyChanged(); } }
    public bool Cloudbase { get => Settings.Profile.Cloudbase; set { Settings.Profile.Cloudbase = value; OnPropertyChanged(); } }
}
