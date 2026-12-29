using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Condor2Nmea.Runtime.Network;
using Xplane2Nmea.App.ViewModels;

namespace Xplane2Nmea.App;

/// <summary>Saves a picture of every page: the smoke test of the user interface.</summary>
internal static class Screenshots
{
    private static readonly string[] Pages = { "uebersicht", "einrichtung", "verkehr", "monitor", "einstellungen" };

    /// <summary>Returns the exit code of the program.</summary>
    public static async Task<int> Take(Window window, MainViewModel vm, string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            await Task.Delay(6000); // let the recording deliver some data
            foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                Application.Current!.RequestedThemeVariant = theme;
                for (var i = 0; i < Pages.Length; i++)
                {
                    vm.PageIndex = i;
                    await Task.Delay(900);
                    Save(window, Path.Combine(directory, $"{i + 1}-{Pages[i]}-{(theme == ThemeVariant.Dark ? "dunkel" : "hell")}.png"));
                }
            }
            await File.WriteAllLinesAsync(Path.Combine(directory, "info.txt"), new[]
            {
                $"System: {System.Runtime.InteropServices.RuntimeInformation.OSDescription} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}",
                $"App Nap verhindert: {Program.AppNapPrevented}",
                $"Daten empfangen: {vm.DataReceived}",
                $"Einstellungen: {Condor2Nmea.Core.Config.SettingsStore.DefaultPath}",
            }.Concat(LocalAddresses.Get().Select(a => $"Adresse: {a.Address} {a.Label}")));
            return vm.DataReceived || vm.IsReplay == false ? 0 : 3;
        }
        catch (Exception ex)
        {
            Program.LogCrash(ex);
            return 1;
        }
    }

    private static void Save(Window window, string path)
    {
        const int scale = 2;
        var size = new PixelSize((int)window.ClientSize.Width * scale, (int)window.ClientSize.Height * scale);
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        bitmap.Save(path);
    }
}
