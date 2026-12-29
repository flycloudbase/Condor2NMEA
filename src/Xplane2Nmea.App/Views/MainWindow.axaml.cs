using Avalonia.Controls;
using Xplane2Nmea.App.ViewModels;

namespace Xplane2Nmea.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel vm)
                return;
            vm.Clipboard = text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
            vm.Browser = url => Launcher.LaunchUriAsync(url);
        };
    }
}
