using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Xplane2Nmea.App.ViewModels;
using Xplane2Nmea.App.Views;

namespace Xplane2Nmea.App;

public sealed partial class App : Application
{
    private MainViewModel? _vm;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var testing = Program.ScreenshotDirectory is not null;
            _vm = new MainViewModel(Program.ReplayFile, isolated: testing);
            var window = new MainWindow { DataContext = _vm };
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => _vm.Shutdown();
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Program.LogCrash(e.Exception);
                e.Handled = !testing; // a problem in the window must not end the bridge during a flight
            };
            if (testing)
                window.Opened += async (_, _) => desktop.Shutdown(await Screenshots.Take(window, _vm, Program.ScreenshotDirectory!));
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void OnSettingsMenu(object? sender, EventArgs e)
    {
        if (_vm is not null)
            _vm.PageIndex = MainViewModel.SettingsPage;
    }
}
