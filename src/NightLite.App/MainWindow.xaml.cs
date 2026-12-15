using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NightLite.App.Helpers;
using NightLite.App.ViewModels;
using Color = System.Windows.Media.Color;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace NightLite.App;

public partial class MainWindow : Window
{
    private const int WmHotkey = 0x0312;
    private const int PauseHotkeyId = 0x4E4C;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private static readonly SolidColorBrush NormalStopBorderBrush = new(Color.FromRgb(0x23, 0x31, 0x4D));
    private static readonly SolidColorBrush DropTargetBorderBrush = new(Color.FromArgb(0xCC, 0xFF, 0x9E, 0x44));

    private readonly MainViewModel _viewModel;
    private Point _dragStartPoint;
    private StopItemViewModel? _draggedStop;
    private IntPtr _windowHandle;
    private HwndSource? _hwndSource;
    private bool _pauseHotkeyRegistered;
    public bool AllowTrueClose { get; set; }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        // Ensure the window handle exists immediately so the global pause shortcut works even when launched --minimized
        _windowHandle = new WindowInteropHelper(this).EnsureHandle();
        DwmHelper.ApplyWindows11Chrome(this);
        _hwndSource = HwndSource.FromHwnd(_windowHandle);
        _hwndSource?.AddHook(WndProc);

        Deactivated += OnWindowDeactivated;
        _viewModel.TryUpdatePauseHotkeyRegistration = TryUpdatePauseHotkeyRegistration;
        if (_viewModel.PauseHotkeyEnabled && !TryUpdatePauseHotkeyRegistration(true))
        {
            _viewModel.NotifyPauseHotkeyRegistrationFailed();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _viewModel.CancelRecordingPauseHotkey();
        if (!AllowTrueClose && _viewModel.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Deactivated -= OnWindowDeactivated;
        _viewModel.TryUpdatePauseHotkeyRegistration = null;
        TryUpdatePauseHotkeyRegistration(false);
        _hwndSource?.RemoveHook(WndProc);

        base.OnClosed(e);
        if (AllowTrueClose || !_viewModel.MinimizeToTray)
        {
            (System.Windows.Application.Current as App)?.ExitApp();
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _viewModel.CancelRecordingPauseHotkey();
    }

    private bool TryUpdatePauseHotkeyRegistration(bool enable)
    {
        if (_windowHandle == IntPtr.Zero) return false;

        if (_pauseHotkeyRegistered)
        {
            UnregisterHotKey(_windowHandle, PauseHotkeyId);
            _pauseHotkeyRegistered = false;
        }

        if (!enable) return true;

        if (RegisterHotKey(
                _windowHandle,
                PauseHotkeyId,
                _viewModel.PauseHotkeyModifiers | ModNoRepeat,
                _viewModel.PauseHotkeyVirtualKey))
        {
            _pauseHotkeyRegistered = true;
            return true;
        }

        return false;
    }

    private void OnPauseHotkeyCaptureClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRecordingPauseHotkey)
        {
            _viewModel.CancelRecordingPauseHotkey();
            return;
        }

        _viewModel.BeginRecordingPauseHotkey();
        if (sender is IInputElement input)
        {
            Keyboard.Focus(input);
        }
    }

    private void OnPauseHotkeyCaptureLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _viewModel.CancelRecordingPauseHotkey();
    }

    private void OnPauseHotkeyCapturePreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_viewModel.IsRecordingPauseHotkey) return;

        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.None || key == Key.ImeProcessed || key == Key.DeadCharProcessed)
            return;

        ModifierKeys mods = Keyboard.Modifiers;
        bool winDown = mods.HasFlag(ModifierKeys.Windows)
                       || Keyboard.IsKeyDown(Key.LWin)
                       || Keyboard.IsKeyDown(Key.RWin);

        if (key == Key.Escape && mods == ModifierKeys.None && !winDown)
        {
            _viewModel.CancelRecordingPauseHotkey();
            return;
        }

        // Ignore bare modifier presses until a primary key is pressed
        if (IsModifierKey(key))
            return;

        uint win32Mods = 0;
        if (mods.HasFlag(ModifierKeys.Control)) win32Mods |= ModControl;
        if (mods.HasFlag(ModifierKeys.Alt)) win32Mods |= ModAlt;
        if (mods.HasFlag(ModifierKeys.Shift)) win32Mods |= ModShift;
        if (winDown) win32Mods |= ModWin;

        bool isStandaloneAllowed = (key >= Key.F1 && key <= Key.F24) || key == Key.Pause;
        if (win32Mods == 0 && !isStandaloneAllowed)
        {
            _viewModel.NotifyInvalidPauseHotkeyAttempt();
            return;
        }

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;

        _viewModel.CommitRecordedPauseHotkey(win32Mods, vk);
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == PauseHotkeyId)
        {
            _viewModel.TriggerPauseHotkey();
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private void OnMinimizeClicked(object sender, RoutedEventArgs e)
    {
        if (_viewModel.MinimizeToTray)
            Hide();
        else
            WindowState = WindowState.Minimized;
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

    private void OnSaveSchedulePreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Flush any in-progress TextBox edit (e.g. Fade minutes or Start Time) before SaveDayScheduleCommand runs
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox focusedBox)
        {
            focusedBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        }
    }

    private void OnStopDragHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is StopItemViewModel stop)
        {
            _dragStartPoint = e.GetPosition(this);
            _draggedStop = stop;
        }
    }

    private void OnStopDragHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedStop is null)
            return;

        Point current = e.GetPosition(this);
        if (Math.Abs(current.Y - _dragStartPoint.Y) >= SystemParameters.MinimumVerticalDragDistance ||
            Math.Abs(current.X - _dragStartPoint.X) >= SystemParameters.MinimumHorizontalDragDistance)
        {
            var stopToDrag = _draggedStop;
            _draggedStop = null;
            if (sender is DependencyObject dragSource)
            {
                DragDrop.DoDragDrop(dragSource, new DataObject(typeof(StopItemViewModel), stopToDrag), DragDropEffects.Move);
            }
        }
    }

    private void OnStopRowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(typeof(StopItemViewModel)) && sender is Border border)
        {
            e.Effects = DragDropEffects.Move;
            border.BorderBrush = DropTargetBorderBrush;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnStopRowDragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border border)
            border.BorderBrush = NormalStopBorderBrush;
    }

    private void OnStopRowDrop(object sender, DragEventArgs e)
    {
        if (sender is Border border)
        {
            border.BorderBrush = NormalStopBorderBrush;
            if (e.Data.GetData(typeof(StopItemViewModel)) is StopItemViewModel source &&
                border.DataContext is StopItemViewModel target)
            {
                _viewModel.ReorderStop(source, target);
            }
        }
        e.Handled = true;
    }
}
