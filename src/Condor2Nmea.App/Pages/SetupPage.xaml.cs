using System.Windows.Controls;

namespace Condor2Nmea.App.Pages;

public partial class SetupPage : Page
{
    public SetupPage()
    {
        DataContext = App.Vm;
        InitializeComponent();
        // continue at the first open step (or the step another page asked for)
        Loaded += (_, _) => App.Vm.EnterSetup();
    }
}
