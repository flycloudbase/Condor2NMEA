using CommunityToolkit.Mvvm.ComponentModel;

namespace Xplane2Nmea.App.ViewModels;

public enum Health { Off, Waiting, Good, Error }

/// <summary>Something with a coloured status dot. The view turns the flags into style classes.</summary>
public abstract partial class StatusItem : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGood), nameof(IsWaiting), nameof(IsError))]
    private Health _health;

    public bool IsGood => Health == Health.Good;
    public bool IsWaiting => Health == Health.Waiting;
    public bool IsError => Health == Health.Error;
}

/// <summary>Overall state at the top of the overview.</summary>
public sealed partial class HeroStatus : StatusItem
{
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private bool _offersSetup;

    public void Set(Health health, string title, string text, bool offerSetup = false)
    {
        Health = health;
        Title = title;
        Text = text;
        OffersSetup = offerSetup;
    }
}

/// <summary>Status card of one kind of input.</summary>
public sealed partial class SourceCard : StatusItem
{
    public SourceCard(string title, string hint)
    {
        Title = title;
        Hint = hint;
    }

    public string Title { get; }
    public string Hint { get; }
    [ObservableProperty] private string _state = "Aus";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private string _rate = "";

    public void Set(Health health, string state, string detail = "", string rate = "")
    {
        Health = health;
        State = state;
        Detail = detail;
        Rate = rate;
    }
}

/// <summary>Status card of one output.</summary>
public sealed partial class OutputCard : StatusItem
{
    public OutputCard(string name) => Name = name;

    public string Name { get; }
    [ObservableProperty] private string _host = "";
    [ObservableProperty] private string _port = "";
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private string _instruction = "";
    /// <summary>What probably goes wrong; empty when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string _problem = "";

    public bool HasProblem => Problem.Length > 0;
    /// <summary>Since when this output waits for a client (null while one is connected).</summary>
    public DateTime? WaitingSince { get; set; }
}

/// <summary>One large value on the overview.</summary>
public sealed partial class InstrumentTile : ObservableObject
{
    public InstrumentTile(string title, string unit, string toolTip)
    {
        Title = title;
        Unit = unit;
        ToolTip = toolTip;
    }

    public string Title { get; }
    public string Unit { get; }
    public string ToolTip { get; }
    [ObservableProperty] private string _value = "–";
}

public sealed record TrafficRow(string Name, string Distance, string Bearing, string Vertical, string Altitude, string Speed,
    string Vario, string Alarm);

public sealed record MonitorRow(string Time, string Direction, string Channel, string Text, bool IsGood, bool IsWaiting, bool IsError);

public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
