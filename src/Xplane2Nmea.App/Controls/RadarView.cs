using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Xplane2Nmea.App.Controls;

/// <summary>Traffic position relative to the own aircraft (metres, north-up).</summary>
public sealed record RadarTarget(double North, double East, double Vertical, string Label, double? Track, int AlarmLevel);

/// <summary>Simple north-up radar like on a FLARM display.</summary>
public sealed class RadarView : Control
{
    public static readonly StyledProperty<IReadOnlyList<RadarTarget>> TargetsProperty =
        AvaloniaProperty.Register<RadarView, IReadOnlyList<RadarTarget>>(nameof(Targets), Array.Empty<RadarTarget>());
    public static readonly StyledProperty<double> RangeKmProperty = AvaloniaProperty.Register<RadarView, double>(nameof(RangeKm), 10);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<RadarView>();
    public static readonly StyledProperty<IBrush?> OwnBrushProperty = AvaloniaProperty.Register<RadarView, IBrush?>(nameof(OwnBrush));

    static RadarView() => AffectsRender<RadarView>(TargetsProperty, RangeKmProperty, ForegroundProperty, OwnBrushProperty);

    public IReadOnlyList<RadarTarget> Targets { get => GetValue(TargetsProperty); set => SetValue(TargetsProperty, value); }
    public double RangeKm { get => GetValue(RangeKmProperty); set => SetValue(RangeKmProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    /// <summary>Colour of the own aircraft.</summary>
    public IBrush? OwnBrush { get => GetValue(OwnBrushProperty); set => SetValue(OwnBrushProperty, value); }

    public static readonly IBrush Above = new SolidColorBrush(Color.Parse("#F4764F")).ToImmutable();
    public static readonly IBrush Level = new SolidColorBrush(Color.Parse("#E0A800")).ToImmutable();
    public static readonly IBrush Below = new SolidColorBrush(Color.Parse("#4CAF50")).ToImmutable();
    private static readonly IBrush Alarm = new SolidColorBrush(Color.Parse("#F85149")).ToImmutable();

    protected override Size MeasureOverride(Size available)
    {
        var s = Math.Min(double.IsInfinity(available.Width) ? 400 : available.Width, double.IsInfinity(available.Height) ? 400 : available.Height);
        return new Size(s, s);
    }

    public override void Render(DrawingContext dc)
    {
        var fg = Foreground ?? Brushes.Gray;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = Math.Min(Bounds.Width, Bounds.Height) / 2 - 18;
        if (radius < 20)
            return;

        void Text(string text, Point at, double size, bool centered = false)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, fg);
            dc.DrawText(ft, centered ? new Point(at.X - ft.Width / 2, at.Y - ft.Height / 2) : at);
        }

        using (dc.PushOpacity(0.35))
        {
            var ring = new Pen(fg, 1, DashStyle.Dash);
            dc.DrawEllipse(null, ring, center, radius, radius);
            dc.DrawEllipse(null, ring, center, radius / 2, radius / 2);
            dc.DrawLine(ring, center - new Point(0, radius), center + new Point(0, radius));
            dc.DrawLine(ring, center - new Point(radius, 0), center + new Point(radius, 0));
        }
        var range = Math.Max(0.5, RangeKm);
        Text("N", new Point(center.X, center.Y - radius - 9), 12, true);
        Text($"{range:0.#} km", new Point(center.X + radius * 0.71 + 2, center.Y - radius * 0.71 - 14), 11);
        Text($"{range / 2:0.#}", new Point(center.X + radius * 0.35 + 2, center.Y - radius * 0.35 - 14), 11);

        var own = new PolylineGeometry(new[]
        {
            center + new Point(0, -9), center + new Point(7, 7), center + new Point(0, 3), center + new Point(-7, 7),
        }, true);
        dc.DrawGeometry(OwnBrush ?? fg, null, own);

        var scale = radius / (range * 1000);
        foreach (var t in Targets)
        {
            var distance = Math.Sqrt(t.North * t.North + t.East * t.East);
            var outside = distance > range * 1000;
            var f = outside ? radius / distance : scale; // far traffic stays visible at the edge
            var p = new Point(center.X + t.East * f, center.Y - t.North * f);
            var brush = t.Vertical > 50 ? Above : t.Vertical < -50 ? Below : Level;
            using (dc.PushOpacity(outside ? 0.45 : 1))
            {
                if (t.AlarmLevel > 0)
                    dc.DrawEllipse(null, new Pen(Alarm, 1.5 + t.AlarmLevel), p, 9 + 2 * t.AlarmLevel, 9 + 2 * t.AlarmLevel);
                dc.DrawEllipse(brush, null, p, 6, 6);
                if (t.Track is { } track)
                {
                    var a = track * Math.PI / 180;
                    dc.DrawLine(new Pen(brush, 2), p, new Point(p.X + Math.Sin(a) * 16, p.Y - Math.Cos(a) * 16));
                }
                Text($"{t.Label}  {t.Vertical:+0;-0;0} m", new Point(p.X + 9, p.Y - 8), 12);
            }
        }
    }
}
