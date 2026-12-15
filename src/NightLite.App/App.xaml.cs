using System.Windows;
using NightLite.App.Helpers;
using NightLite.App.ViewModels;
using NightLite.App.Views;
using NightLite.Infrastructure.Brightness;
using NightLite.Infrastructure.Registry;
using NightLite.Infrastructure.Storage;
using NightLite.Infrastructure.Watchers;
using WinForms = System.Windows.Forms;

namespace NightLite.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = "NightLite_SingleInstance_Mutex";
    private const string ShutdownEventName = "NightLite_Shutdown_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _shutdownEvent;
    private RegisteredWaitHandle? _shutdownWaitRegistration;
    private NativeNightLightService? _nightLightService;
    private ForegroundMonitorService? _foregroundMonitor;
    private LaptopBrightnessService? _brightnessService;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private TrayFlyoutWindow? _trayFlyout;
    private WinForms.NotifyIcon? _notifyIcon;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Allow installer / uninstaller to gracefully close a running (possibly tray-minimized) instance
        if (e.Args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var existingShutdown = EventWaitHandle.OpenExisting(ShutdownEventName);
                existingShutdown.Set();
            }
            catch
            {
                // No running Night Lite instance to signal
            }
            Shutdown();
            return;
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "Night Lite is already running in your system tray.",
                "Night Lite",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _shutdownEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ShutdownEventName);
        _shutdownWaitRegistration = ThreadPool.RegisterWaitForSingleObject(
            _shutdownEvent,
            (_, _) => Dispatcher.BeginInvoke(ExitApp),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: true);

        _nightLightService = new NativeNightLightService();
        _foregroundMonitor = new ForegroundMonitorService();
        _brightnessService = new LaptopBrightnessService();
        var settingsStore = new SettingsStore();
        _viewModel = new MainViewModel(_nightLightService, _foregroundMonitor, _brightnessService, settingsStore);

        _mainWindow = new MainWindow(_viewModel);
        _trayFlyout = new TrayFlyoutWindow(_viewModel, ShowMainWindow);

        SetupTrayIcon();
        _viewModel.TrayIconRefreshRequested += RefreshTrayIcon;
        _viewModel.AppExitRequested += ExitApp;
        RefreshTrayIcon();

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            ShowMainWindow();
        }
    }

    private void SetupTrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip
        {
            Renderer = new DarkTrayMenuRenderer(),
            ShowImageMargin = false,
            ShowCheckMargin = false,
            BackColor = System.Drawing.Color.FromArgb(14, 21, 37),
            ForeColor = System.Drawing.Color.FromArgb(241, 245, 249),
            Font = new System.Drawing.Font("Segoe UI", 9.5f, System.Drawing.FontStyle.Regular),
            Padding = new WinForms.Padding(2, 6, 2, 6),
            AutoSize = true
        };

        menu.HandleCreated += (_, _) => DwmHelper.ApplyWindows11MenuChrome(menu.Handle);
        menu.Opening += (_, _) => DwmHelper.ApplyWindows11MenuChrome(menu.Handle);

        WinForms.ToolStripMenuItem MakeItem(string text, EventHandler onClick, string? tag = null, bool bold = false)
        {
            var item = new WinForms.ToolStripMenuItem(text, null, onClick)
            {
                Tag = tag,
                AutoSize = false,
                Width = 196,
                Height = 32,
                Padding = new WinForms.Padding(6, 0, 6, 0),
                Margin = new WinForms.Padding(0, 1, 0, 1)
            };
            if (bold)
                item.Font = new System.Drawing.Font("Segoe UI", 9.5f, System.Drawing.FontStyle.Bold);
            return item;
        }

        menu.Items.Add(MakeItem("Open Night Lite", (_, _) => ShowMainWindow(), tag: "accent", bold: true));
        menu.Items.Add(new WinForms.ToolStripSeparator { AutoSize = false, Width = 196, Height = 10 });
        menu.Items.Add(MakeItem("Toggle Night Light", (_, _) => _viewModel?.ToggleNightLightCommand.Execute(null)));
        menu.Items.Add(MakeItem("Pause 30 Minutes", (_, _) => _viewModel?.PauseForMinutesCommand.Execute("30")));
        menu.Items.Add(MakeItem("Pause 1 Hour", (_, _) => _viewModel?.PauseForMinutesCommand.Execute("60")));
        menu.Items.Add(MakeItem("Resume Schedule", (_, _) => _viewModel?.ResumeFromPauseCommand.Execute(null)));
        menu.Items.Add(new WinForms.ToolStripSeparator { AutoSize = false, Width = 196, Height = 10 });
        menu.Items.Add(MakeItem("Exit Night Lite", (_, _) => ExitApp(), tag: "danger"));

        _notifyIcon = new WinForms.NotifyIcon
        {
            Text = "Night Lite",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left)
            {
                Dispatcher.Invoke(() =>
                {
                    if (_trayFlyout is null) return;
                    if (_trayFlyout.IsVisible)
                        _trayFlyout.Hide();
                    else
                        _trayFlyout.ShowNearTray();
                });
            }
        };

        _notifyIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMainWindow);
    }

    private void RefreshTrayIcon()
    {
        if (_notifyIcon is null || _viewModel is null) return;

        Dispatcher.Invoke(() =>
        {
            var oldIcon = _notifyIcon.Icon;
            _notifyIcon.Icon = DwmHelper.CreateTrayIcon(_viewModel.IsNightLightEnabled, _viewModel.IsPaused || _viewModel.IsConditionallySuppressed);
            oldIcon?.Dispose();

            string state = _viewModel.IsPaused
                ? "Paused"
                : _viewModel.IsConditionallySuppressed
                    ? "Auto-Paused"
                    : _viewModel.IsNightLightEnabled
                        ? $"ON · {_viewModel.Kelvin}K"
                        : "OFF · Daylight";
            _notifyIcon.Text = $"Night Lite ({state})";
        });
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null) return;
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private bool _isExiting;

    public void ExitApp()
    {
        if (_isExiting) return;
        _isExiting = true;

        _viewModel?.RestoreOriginalBrightnessOnExit();

        if (_trayFlyout is not null)
        {
            _trayFlyout.Close();
        }

        if (_mainWindow is not null)
        {
            _mainWindow.AllowTrueClose = true;
            if (_mainWindow.IsLoaded)
                _mainWindow.Close();
        }

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Icon?.Dispose();
            _notifyIcon.Dispose();
        }

        _viewModel?.RestoreOriginalBrightnessOnExit();
        _viewModel?.Dispose();
        _brightnessService?.Dispose();
        _foregroundMonitor?.Dispose();
        _nightLightService?.Dispose();
        _shutdownWaitRegistration?.Unregister(null);
        _shutdownWaitRegistration = null;
        _shutdownEvent?.Dispose();
        _shutdownEvent = null;
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
