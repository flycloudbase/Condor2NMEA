using Avalonia.Controls;
using Xplane2Nmea.App.ViewModels;

namespace Xplane2Nmea.App.Views;

public sealed partial class MonitorPage : UserControl
{
    public MonitorPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                vm.MonitorAppended += () =>
                {
                    if (IsVisible && vm.Monitor.Count > 0)
                        Lines.ScrollIntoView(vm.Monitor.Count - 1);
                };
        };
    }
}
