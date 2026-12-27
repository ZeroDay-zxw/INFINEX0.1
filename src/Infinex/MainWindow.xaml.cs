using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Infinex.Models;
using Infinex.Services;
using Forms = System.Windows.Forms;

namespace Infinex;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly HardwareMonitorService _monitor = new();
    private readonly ObservableCollection<SensorItem> _ringSensors = new();
    private readonly ObservableCollection<SensorItem> _valueSensors = new();

    private readonly DispatcherTimer _pollTimer = new();
    private readonly DispatcherTimer _topmostWatchdog = new();

    private TaskbarWidgetWindow? _taskbarWidget;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _trayTopmostItem;
    private Forms.ToolStripMenuItem? _trayClickThroughItem;
    private Forms.ToolStripMenuItem? _trayVisibilityItem;
    private readonly Dictionary<DisplayLayoutMode, Forms.ToolStripMenuItem> _trayDisplayModeItems = new();
    private readonly Dictionary<TaskbarPositionPreset, Forms.ToolStripMenuItem> _trayTaskbarPosItems = new();
    private readonly Dictionary<int, Forms.ToolStripMenuItem> _trayRateItems = new();
    private readonly Dictionary<GlassBackdropMode, Forms.ToolStripMenuItem> _trayBackdropItems = new();
    private readonly Dictionary<AppThemeMode, Forms.ToolStripMenuItem> _trayThemeItems = new();

    private HwndSource? _hwndSource;
    private SettingsWindow? _openSettingsWindow;
    private bool _isPolling;
    private bool _isPaused;
    private bool _isClickThrough;
    private bool _isExplicitExit;
    private bool _isHiddenByUser;

    public MainWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        RingItemsControl.ItemsSource = _ringSensors;
        ValueItemsControl.ItemsSource = _valueSensors;

        RestoreWindowGeometry();

        _pollTimer.Tick += PollTimer_Tick;
        _topmostWatchdog.Interval = TimeSpan.FromMilliseconds(1500);
        _topmostWatchdog.Tick += TopmostWatchdog_Tick;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Deactivated += MainWindow_Deactivated;
        Closing += MainWindow_Closing;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        // Register WndProc hook BEFORE applying backdrop so WM_NCACTIVATE is intercepted from frame 1
        _hwndSource?.AddHook(WndProc);

        ApplyWindowVisuals();
        ApplyTopmostState();
        RegisterGlobalHotkeys();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        InitializeTrayIcon();
        ApplySpacingState();

        _taskbarWidget = new TaskbarWidgetWindow(_settings, () =>
        {
            SettingsService.Save(_settings);
            SyncTrayMenuChecks();
        });

        bool pawnIoNow = Win32Helper.IsPawnIOInstalled();
        bool needDiscovery = !_settings.HasCompletedInitialScan
                             || _settings.Sensors.Count == 0
                             || (pawnIoNow && !_settings.LastScanHadPawnIO);

        if (needDiscovery)
        {
            // One-time full discovery scan (first launch, or once right after PawnIO driver is newly installed)
            LoadingPanel.Visibility = Visibility.Visible;
            MonitorScrollViewer.Visibility = Visibility.Collapsed;

            var discovered = await _monitor.PerformFullDiscoveryAsync(_settings.Sensors);
            _settings.Sensors = discovered;
            _settings.HasCompletedInitialScan = true;
            _settings.LastScanHadPawnIO = pawnIoNow;
            _settings.LastFullScanUtc = DateTime.UtcNow;
            SettingsService.Save(_settings);

            LoadingPanel.Visibility = Visibility.Collapsed;
            MonitorScrollViewer.Visibility = Visibility.Visible;
        }

        // Subsequent launches & normal operation: ONLY monitor sensors checked for active mode(s)
        ApplyDisplayLayoutVisibility();
        await ApplySelectedSensorsAndStartPollingAsync();
    }

    private void ApplyDisplayLayoutVisibility()
    {
        if (_isHiddenByUser)
        {
            Hide();
            _taskbarWidget?.Hide();
            SyncTrayMenuChecks();
            return;
        }

        bool showFloating = _settings.DisplayMode is DisplayLayoutMode.FloatingOnly or DisplayLayoutMode.Both;
        bool showTaskbar = _settings.DisplayMode is DisplayLayoutMode.TaskbarOnly or DisplayLayoutMode.Both;

        if (showFloating)
        {
            if (!IsVisible)
            {
                Show();
                WindowState = WindowState.Normal;
            }
            ApplyWindowVisuals();
            ApplyTopmostState();
        }
        else
        {
            Hide();
        }

        if (_taskbarWidget != null)
        {
            if (showTaskbar)
            {
                _taskbarWidget.UpdateLayoutAndPosition();
                if (!_taskbarWidget.IsVisible)
                    _taskbarWidget.Show();
                _taskbarWidget.RepositionOnTaskbar();
            }
            else
            {
                _taskbarWidget.Hide();
            }
        }

        SyncTrayMenuChecks();
    }

    private async Task ApplySelectedSensorsAndStartPollingAsync()
    {
        _pollTimer.Stop();

        RebuildDisplayedCollections();
        _taskbarWidget?.RefreshItems();

        await _monitor.ConfigureTargetedMonitoringAsync(_settings.Sensors, _settings.DisplayMode);

        await RunSinglePollAsync();

        RestartPollTimer();
    }

    private void RebuildDisplayedCollections()
    {
        _ringSensors.Clear();
        _valueSensors.Clear();

        var selected = _settings.Sensors
            .Where(s => s.IsSelected)
            .OrderBy(s => s.SortOrder)
            .ToList();

        foreach (var item in selected)
        {
            if (item.SupportsRing && item.DisplayMode == SensorDisplayMode.Ring)
                _ringSensors.Add(item);
            else
                _valueSensors.Add(item);
        }

        EmptyStateText.Visibility = selected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RestartPollTimer()
    {
        _pollTimer.Stop();

        if (_isPaused || _settings.RefreshIntervalMs <= 0)
            return;

        _pollTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.RefreshIntervalMs, 250, 10000));
        _pollTimer.Start();
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        await RunSinglePollAsync();
    }

    private async Task RunSinglePollAsync()
    {
        if (_isPolling || _monitor.ActiveSensorCount == 0)
            return;

        _isPolling = true;
        try
        {
            var snapshot = await Task.Run(() => _monitor.PollSelectedSensors());
            for (int i = 0; i < snapshot.Count; i++)
            {
                var (item, value) = snapshot[i];
                item.UpdateLiveValue(value);
            }
        }
        finally
        {
            _isPolling = false;
        }
    }

    private void ApplyWindowVisuals()
    {
        ThemeService.ApplyTheme(_settings.ThemeMode, _settings.WindowOpacity);
        // Official Windows 11 Acrylic/Mica kept permanently active via WM_NCACTIVATE hook
        Win32Helper.ApplyNativeAlwaysActiveGlass(
            this,
            ThemeService.IsDarkModeActive,
            _settings.BackdropMode,
            hideBorder: true);
    }

    private void ApplySpacingState()
    {
        MonitorScrollViewer.Padding = _settings.IsCompactMode
            ? new Thickness(14, 11, 14, 11)
            : new Thickness(20, 18, 20, 18);

        RingItemsControl.Margin = _settings.IsCompactMode
            ? new Thickness(0, 0, 0, 8)
            : new Thickness(0, 0, 0, 14);
    }

    private void ApplyTopmostState()
    {
        Win32Helper.SetTopmost(this, _settings.IsTopmost, activate: false);

        if (_settings.IsTopmost)
            _topmostWatchdog.Start();
        else
            _topmostWatchdog.Stop();

        SyncTrayMenuChecks();
    }

    private void SetClickThrough(bool enabled)
    {
        _isClickThrough = enabled;
        Win32Helper.SetClickThrough(this, enabled);
        if (!enabled)
        {
            // Re-assert permanent glass cleanly after removing WS_EX_LAYERED
            ApplyWindowVisuals();
        }
        SyncTrayMenuChecks();
    }

    private void TopmostWatchdog_Tick(object? sender, EventArgs e)
    {
        if (_settings.IsTopmost && IsVisible && WindowState != WindowState.Minimized)
        {
            Win32Helper.SetTopmost(this, true, activate: false);
        }
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        if (_settings.IsTopmost && IsVisible && WindowState != WindowState.Minimized)
        {
            Win32Helper.SetTopmost(this, true, activate: false);
        }
    }

    private void RegisterGlobalHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            Win32Helper.RegisterHotKey(
                hwnd,
                Win32Helper.HOTKEY_ID_TOGGLE_CLICKTHROUGH,
                Win32Helper.MOD_CONTROL | Win32Helper.MOD_SHIFT,
                Win32Helper.VK_T);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Win32Helper.WM_NCACTIVATE:
                // Lie to DWM that the frame is ALWAYS active (wParam = 1) so Windows 11 Acrylic
                // frosted glass NEVER drops or turns gray when clicking other windows/apps/games.
                handled = true;
                return Win32Helper.DefWindowProc(hwnd, Win32Helper.WM_NCACTIVATE, new IntPtr(1), new IntPtr(-1));

            case Win32Helper.WM_NCCALCSIZE when wParam != IntPtr.Zero:
                // Remove all native non-client titlebar/border strips cleanly
                handled = true;
                return IntPtr.Zero;

            case Win32Helper.WM_NCHITTEST:
                int hit = Win32Helper.HitTestResizeBorder(hwnd, lParam, borderPx: 8);
                if (hit != Win32Helper.HTCLIENT)
                {
                    handled = true;
                    return new IntPtr(hit);
                }
                break;

            case Win32Helper.WM_HOTKEY when wParam.ToInt32() == Win32Helper.HOTKEY_ID_TOGGLE_CLICKTHROUGH:
                SetClickThrough(!_isClickThrough);
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Tunneling mouse down handler: click & hold ANYWHERE inside the window drags smoothly
    /// (while preserving 7px outer edges for native resizing).
    /// </summary>
    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;

        var pos = e.GetPosition(this);
        const double edge = 7.0;
        bool isResizeEdge = pos.X <= edge || pos.X >= ActualWidth - edge ||
                            pos.Y <= edge || pos.Y >= ActualHeight - edge;
        if (isResizeEdge) return;

        e.Handled = true;
        try
        {
            DragMove();
            SaveWindowGeometry();
            SettingsService.Save(_settings);
        }
        catch { }
    }

    private async void OpenSettingsWindow()
    {
        if (_openSettingsWindow != null)
        {
            _openSettingsWindow.Activate();
            return;
        }

        if (_isClickThrough)
            SetClickThrough(false);

        var settingsWin = new SettingsWindow(_settings, _monitor, OnLiveSettingsChanged);
        _openSettingsWindow = settingsWin;
        settingsWin.ShowDialog();
        _openSettingsWindow = null;

        SettingsService.Save(_settings);
        ApplyDisplayLayoutVisibility();
        ApplySpacingState();
        ApplyTopmostState();
        SyncTrayMenuChecks();
        await ApplySelectedSensorsAndStartPollingAsync();
    }

    private void OnLiveSettingsChanged()
    {
        ApplyDisplayLayoutVisibility();
        ApplyWindowVisuals();
        ApplySpacingState();
        ApplyTopmostState();
        _taskbarWidget?.UpdateLayoutAndPosition();
        RestartPollTimer();
        SyncTrayMenuChecks();
    }

    private void InitializeTrayIcon()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Text = "INFINEX 硬件监测（右键打开设置）",
            Icon = CreateMinimalTrayIcon(),
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();

        // 1. Primary entry: Settings
        var settingsItem = new Forms.ToolStripMenuItem("设置与传感器选择...");
        settingsItem.Font = new Font(settingsItem.Font, System.Drawing.FontStyle.Bold);
        settingsItem.Click += (_, _) => Dispatcher.Invoke(OpenSettingsWindow);
        menu.Items.Add(settingsItem);

        menu.Items.Add(new Forms.ToolStripSeparator());

        // 2. Display Mode submenu (Floating / Taskbar Compact / Both)
        var modeMenu = new Forms.ToolStripMenuItem("显示模式");
        foreach (var (mode, label) in new[]
        {
            (DisplayLayoutMode.FloatingOnly, "毛玻璃浮窗模式"),
            (DisplayLayoutMode.TaskbarOnly, "简洁模式（仅状态栏）"),
            (DisplayLayoutMode.Both, "双显模式（浮窗 + 状态栏）")
        })
        {
            var mItem = new Forms.ToolStripMenuItem(label);
            mItem.Click += async (_, _) =>
            {
                await Dispatcher.InvokeAsync(async () =>
                {
                    _isHiddenByUser = false;
                    _settings.DisplayMode = mode;
                    SettingsService.Save(_settings);
                    ApplyDisplayLayoutVisibility();
                    await ApplySelectedSensorsAndStartPollingAsync();
                });
            };
            _trayDisplayModeItems[mode] = mItem;
            modeMenu.DropDownItems.Add(mItem);
        }
        menu.Items.Add(modeMenu);

        // 3. Taskbar position submenu
        var posMenu = new Forms.ToolStripMenuItem("状态栏显示位置");
        foreach (var (preset, label) in new[]
        {
            (TaskbarPositionPreset.Left, "状态栏左侧"),
            (TaskbarPositionPreset.CenterLeft, "状态栏中左"),
            (TaskbarPositionPreset.Right, "状态栏右侧（托盘旁）"),
            (TaskbarPositionPreset.Custom, "自定义位置（可横向拖动）")
        })
        {
            var pItem = new Forms.ToolStripMenuItem(label);
            pItem.Click += (_, _) => Dispatcher.Invoke(() =>
            {
                _settings.TaskbarPosition = preset;
                SettingsService.Save(_settings);
                _taskbarWidget?.RepositionOnTaskbar();
                SyncTrayMenuChecks();
            });
            _trayTaskbarPosItems[preset] = pItem;
            posMenu.DropDownItems.Add(pItem);
        }
        menu.Items.Add(posMenu);

        menu.Items.Add(new Forms.ToolStripSeparator());

        // 4. Topmost & Click-through
        _trayTopmostItem = new Forms.ToolStripMenuItem("浮窗始终置顶");
        _trayTopmostItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            _settings.IsTopmost = !_settings.IsTopmost;
            ApplyTopmostState();
            SettingsService.Save(_settings);
        });
        menu.Items.Add(_trayTopmostItem);

        _trayClickThroughItem = new Forms.ToolStripMenuItem("浮窗鼠标穿透 (Ctrl+Shift+T)");
        _trayClickThroughItem.Click += (_, _) => Dispatcher.Invoke(() => SetClickThrough(!_isClickThrough));
        menu.Items.Add(_trayClickThroughItem);

        // 5. Refresh rate submenu
        var rateMenu = new Forms.ToolStripMenuItem("刷新频率");
        (int Ms, string Label)[] rateOptions =
        [
            (500, "0.5 秒"),
            (1000, "1 秒 (推荐)"),
            (2000, "2 秒"),
            (3000, "3 秒"),
            (5000, "5 秒"),
            (0, "暂停刷新")
        ];
        foreach (var (ms, label) in rateOptions)
        {
            var rateItem = new Forms.ToolStripMenuItem(label);
            rateItem.Click += (_, _) => Dispatcher.Invoke(() =>
            {
                if (ms == 0)
                {
                    _isPaused = true;
                }
                else
                {
                    _isPaused = false;
                    _settings.RefreshIntervalMs = ms;
                    SettingsService.Save(_settings);
                }
                RestartPollTimer();
                SyncTrayMenuChecks();
            });
            _trayRateItems[ms] = rateItem;
            rateMenu.DropDownItems.Add(rateItem);
        }
        menu.Items.Add(rateMenu);

        // 6. Glass material submenu
        var backdropMenu = new Forms.ToolStripMenuItem("玻璃质感");
        foreach (var (mode, label) in new[]
        {
            (GlassBackdropMode.Acrylic, "磨砂玻璃 (Acrylic)"),
            (GlassBackdropMode.Mica, "云母通透 (Mica)")
        })
        {
            var bItem = new Forms.ToolStripMenuItem(label);
            bItem.Click += (_, _) => Dispatcher.Invoke(() =>
            {
                _settings.BackdropMode = mode;
                ApplyWindowVisuals();
                SettingsService.Save(_settings);
                SyncTrayMenuChecks();
            });
            _trayBackdropItems[mode] = bItem;
            backdropMenu.DropDownItems.Add(bItem);
        }
        menu.Items.Add(backdropMenu);

        // 7. Theme submenu
        var themeMenu = new Forms.ToolStripMenuItem("外观主题");
        foreach (var (mode, label) in new[]
        {
            (AppThemeMode.System, "跟随系统"),
            (AppThemeMode.Light, "浅色玻璃"),
            (AppThemeMode.Dark, "深色玻璃")
        })
        {
            var tItem = new Forms.ToolStripMenuItem(label);
            tItem.Click += (_, _) => Dispatcher.Invoke(() =>
            {
                _settings.ThemeMode = mode;
                ApplyWindowVisuals();
                SettingsService.Save(_settings);
                SyncTrayMenuChecks();
            });
            _trayThemeItems[mode] = tItem;
            themeMenu.DropDownItems.Add(tItem);
        }
        menu.Items.Add(themeMenu);

        menu.Items.Add(new Forms.ToolStripSeparator());

        // 8. Hide / Show all & Exit
        _trayVisibilityItem = new Forms.ToolStripMenuItem("隐藏全部监测视图");
        _trayVisibilityItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            _isHiddenByUser = !_isHiddenByUser;
            ApplyDisplayLayoutVisibility();
        });
        menu.Items.Add(_trayVisibilityItem);

        var exitItem = new Forms.ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => Dispatcher.Invoke(ExitApplication);
        menu.Items.Add(exitItem);

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(OpenSettingsWindow);

        SyncTrayMenuChecks();
    }

    private void SyncTrayMenuChecks()
    {
        if (_trayTopmostItem != null)
            _trayTopmostItem.Checked = _settings.IsTopmost;

        if (_trayClickThroughItem != null)
            _trayClickThroughItem.Checked = _isClickThrough;

        if (_trayVisibilityItem != null)
            _trayVisibilityItem.Text = _isHiddenByUser ? "恢复显示监测视图" : "隐藏全部监测视图";

        foreach (var (mode, item) in _trayDisplayModeItems)
            item.Checked = (mode == _settings.DisplayMode);

        foreach (var (preset, item) in _trayTaskbarPosItems)
            item.Checked = (preset == _settings.TaskbarPosition);

        int activeRate = _isPaused ? 0 : _settings.RefreshIntervalMs;
        foreach (var (ms, item) in _trayRateItems)
            item.Checked = (ms == activeRate);

        foreach (var (mode, item) in _trayBackdropItems)
            item.Checked = (mode == _settings.BackdropMode);

        foreach (var (mode, item) in _trayThemeItems)
            item.Checked = (mode == _settings.ThemeMode);
    }

    private static System.Drawing.Icon CreateMinimalTrayIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/infinex.ico"));
            if (streamInfo?.Stream != null)
            {
                using var stream = streamInfo.Stream;
                return new System.Drawing.Icon(stream, new System.Drawing.Size(32, 32));
            }
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            try
            {
                var associated = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                if (associated != null) return associated;
            }
            catch { }
        }

        return SystemIcons.Application;
    }

    private void RestoreWindowGeometry()
    {
        Width = Math.Clamp(_settings.WindowWidth, MinWidth, 900);
        Height = Math.Clamp(_settings.WindowHeight, MinHeight, 1200);

        if (_settings.WindowLeft.HasValue && _settings.WindowTop.HasValue)
        {
            double left = _settings.WindowLeft.Value;
            double top = _settings.WindowTop.Value;
            if (left >= SystemParameters.VirtualScreenLeft - 50 &&
                left <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80 &&
                top >= SystemParameters.VirtualScreenTop - 20 &&
                top <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
                return;
            }
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.WorkArea.Right - Width - 22;
        Top = SystemParameters.WorkArea.Top + 22;
    }

    private void SaveWindowGeometry()
    {
        if (WindowState == WindowState.Normal)
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        _taskbarWidget?.Close();
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isExplicitExit && _settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            _isHiddenByUser = true;
            ApplyDisplayLayoutVisibility();
            return;
        }

        _pollTimer.Stop();
        _topmostWatchdog.Stop();
        SaveWindowGeometry();
        SettingsService.Save(_settings);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            Win32Helper.UnregisterHotKey(hwnd, Win32Helper.HOTKEY_ID_TOGGLE_CLICKTHROUGH);

        _hwndSource?.RemoveHook(WndProc);

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _taskbarWidget?.Close();
        _monitor.Dispose();
    }
}
