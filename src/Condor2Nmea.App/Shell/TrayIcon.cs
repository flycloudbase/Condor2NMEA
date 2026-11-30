using System.Runtime.InteropServices;
using Condor2Nmea.App.ViewModels;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Condor2Nmea.App.Shell;

/// <summary>
/// Icon in the notification area: the app icon with a coloured status dot (green = all connected, yellow = waiting,
/// red = problem, grey = stopped). Click opens the window; the menu starts/stops the bridge or quits.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Drawing.Icon _baseIcon;
    private readonly Forms.ToolStripMenuItem _startStop;
    private Health? _shownHealth;
    private IntPtr _handle;
    private bool _balloonShown;

    public TrayIcon(Action open, Action startStop, Action quit, Func<bool> isRunning)
    {
        var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Condor2NMEA.ico"))!.Stream;
        _baseIcon = new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);

        var menu = new Forms.ContextMenuStrip();
        var openItem = new Forms.ToolStripMenuItem("Condor2NMEA öffnen", null, (_, _) => open());
        openItem.Font = new Drawing.Font(openItem.Font, Drawing.FontStyle.Bold);
        _startStop = new Forms.ToolStripMenuItem("Stoppen", null, (_, _) => startStop());
        menu.Items.Add(openItem);
        menu.Items.Add(_startStop);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(new Forms.ToolStripMenuItem("Beenden", null, (_, _) => quit()));
        menu.Opening += (_, _) => _startStop.Text = isRunning() ? "Brücke stoppen" : "Brücke starten";

        _icon = new Forms.NotifyIcon
        {
            ContextMenuStrip = menu,
            Text = "Condor2NMEA",
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                open();
        };
        _icon.BalloonTipClicked += (_, _) => open();
        Update(Health.Off, "Condor2NMEA");
    }

    /// <summary>Sets status dot and tooltip (Windows allows at most 127 characters).</summary>
    public void Update(Health health, string text)
    {
        var tip = "Condor2NMEA – " + text;
        _icon.Text = tip.Length > 127 ? tip[..126] + "…" : tip;
        if (_shownHealth == health)
            return;
        _shownHealth = health;
        var old = _handle;
        using (var bmp = Render(_baseIcon, health))
        {
            _handle = bmp.GetHicon();
            _icon.Icon = Drawing.Icon.FromHandle(_handle);
        }
        if (old != IntPtr.Zero)
            DestroyIcon(old);
    }

    /// <summary>Tells once per session that the program keeps running in the notification area.</summary>
    public void ShowHiddenHint()
    {
        if (_balloonShown)
            return;
        _balloonShown = true;
        _icon.ShowBalloonTip(4000, "Condor2NMEA läuft weiter",
            "Das Programm gibt die Daten im Hintergrund weiter. Klick auf das Symbol öffnet es wieder.", Forms.ToolTipIcon.Info);
    }

    private static Drawing.Bitmap Render(Drawing.Icon baseIcon, Health health)
    {
        var bmp = baseIcon.ToBitmap();
        using var g = Drawing.Graphics.FromImage(bmp);
        g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var d = Math.Max(6, bmp.Width * 7 / 16);
        var rect = new Drawing.Rectangle(bmp.Width - d, bmp.Height - d, d - 1, d - 1);
        var color = health switch
        {
            Health.Good => Drawing.Color.FromArgb(0x3F, 0xB9, 0x50),
            Health.Waiting => Drawing.Color.FromArgb(0xE3, 0xA0, 0x08),
            Health.Error => Drawing.Color.FromArgb(0xF8, 0x51, 0x49),
            _ => Drawing.Color.FromArgb(0x8B, 0x94, 0x9E),
        };
        using var fill = new Drawing.SolidBrush(color);
        using var border = new Drawing.Pen(Drawing.Color.White, Math.Max(1, bmp.Width / 16f));
        g.FillEllipse(fill, rect);
        g.DrawEllipse(border, rect);
        return bmp;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _baseIcon.Dispose();
        if (_handle != IntPtr.Zero)
            DestroyIcon(_handle);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}
