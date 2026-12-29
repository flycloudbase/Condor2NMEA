using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Condor2Nmea.Core.Config;
using Condor2Nmea.Runtime.XPlane;

namespace Xplane2Nmea.App;

internal static class Program
{
    /// <summary>--replay &lt;file&gt;: play a recording instead of asking X-Plane.</summary>
    public static string? ReplayFile { get; private set; }

    /// <summary>--screenshot &lt;dir&gt;: save a picture of every page and exit (used by CI).</summary>
    public static string? ScreenshotDirectory { get; private set; }

    public static bool AppNapPrevented { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        Product.Name = Product.Xplane2nmea;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--screenshot") ScreenshotDirectory = args[i + 1];
            if (args[i] == "--replay") ReplayFile = args[i + 1];
        }
        AppNapPrevented = MacAppNap.Prevent("Flugdaten an den Flugcomputer weitergeben");
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();

    public static void LogCrash(Exception ex)
    {
        try
        {
            var dir = ScreenshotDirectory ?? SettingsStore.AppDataDirectory;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"{DateTime.Now:O}\n{ex}\n\n");
        }
        catch (Exception)
        {
            // nothing else we can do
        }
    }
}
