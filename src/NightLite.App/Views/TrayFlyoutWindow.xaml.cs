using System.Windows;
using NightLite.App.ViewModels;

namespace NightLite.App.Views;

public partial class TrayFlyoutWindow : Window
{
    private readonly Action _openMainAction;

    public TrayFlyoutWindow(MainViewModel vm, Action openMainAction)
    {
        InitializeComponent();
        DataContext = vm;
        _openMainAction = openMainAction;
    }

    public void ShowNearTray()
    {
        var workArea = SystemParameters.WorkArea;
        Show();
        UpdateLayout();
        Left = Math.Max(12, workArea.Right - ActualWidth - 8);
        Top = Math.Max(12, workArea.Bottom - ActualHeight - 8);
        Activate();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        Hide();
    }

    private void OnOpenMainClicked(object sender, RoutedEventArgs e)
    {
        Hide();
        _openMainAction();
    }
}
