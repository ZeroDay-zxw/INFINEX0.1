using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Infinex.Models;
using Infinex.Services;

namespace Infinex;

public sealed class SidebarCategoryItem
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Badge { get; set; } = string.Empty;
}

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly HardwareMonitorService _monitor;
    private readonly Action _onLiveSettingsChanged;
    private readonly ObservableCollection<SidebarCategoryItem> _categories = new();
    private bool _isInitializing = true;
    private string _activeCategoryKey = "__FLOATING__";

    public SettingsWindow(AppSettings settings, HardwareMonitorService monitor, Action onLiveSettingsChanged)
    {
        InitializeComponent();
        _settings = settings;
        _monitor = monitor;
        _onLiveSettingsChanged = onLiveSettingsChanged;

        SourceInitialized += (_, _) =>
        {
            Win32Helper.ApplyNativeAlwaysActiveGlass(
                this,
                ThemeService.IsDarkModeActive,
                GlassBackdropMode.Acrylic,
                hideBorder: false);
        };

        Loaded += SettingsWindow_Loaded;
    }

    private void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;

        HideZeroCheckBox.IsChecked = _settings.HideZeroSensorsInPicker;
        TopmostCheckBox.IsChecked = _settings.IsTopmost;
        CompactModeCheckBox.IsChecked = _settings.IsCompactMode;
        OpacitySlider.Value = Math.Clamp(_settings.WindowOpacity, 0.05, 0.85);
        OpacityValueText.Text = $"{Math.Round(_settings.WindowOpacity * 100)}%";

        TaskbarOffsetSlider.Value = Math.Clamp(_settings.TaskbarCustomOffsetPercent, 0.0, 1.0);
        TaskbarOffsetText.Text = $"{Math.Round(_settings.TaskbarCustomOffsetPercent * 100)}%";
        TaskbarTwoRowCheckBox.IsChecked = _settings.TaskbarTwoRowLayout;
        TaskbarFontSlider.Value = Math.Clamp(_settings.TaskbarFontSize, 10.0, 14.0);
        TaskbarFontText.Text = $"{_settings.TaskbarFontSize:0.0}";

        SelectRefreshRadio(_settings.RefreshIntervalMs);
        SelectThemeRadio(_settings.ThemeMode);
        SelectBackdropRadio(_settings.BackdropMode);
        SelectDisplayModeRadio(_settings.DisplayMode);
        SelectTaskbarPosRadio(_settings.TaskbarPosition);
        RefreshAdminAndDriverSection();

        RebuildSidebarCategories();
        CategoryListBox.SelectedIndex = 0;

        _isInitializing = false;
        RefreshSensorList();
        UpdateSelectionSummary();
    }

    private void RebuildSidebarCategories()
    {
        var currentKey = (_categories.FirstOrDefault(c => c.Key == _activeCategoryKey))?.Key ?? "__FLOATING__";
        _categories.Clear();

        _categories.Add(new SidebarCategoryItem
        {
            Key = "__FLOATING__",
            Title = "浮窗已选",
            Badge = _settings.Sensors.Count(s => s.IsSelected).ToString()
        });

        _categories.Add(new SidebarCategoryItem
        {
            Key = "__TASKBAR__",
            Title = "状态栏已选",
            Badge = _settings.Sensors.Count(s => s.IsSelectedInTaskbar).ToString()
        });

        string[] orderedCategories = ["CPU", "显卡", "内存", "风扇", "主板", "存储", "电源", "网络", "其他"];
        foreach (var cat in orderedCategories)
        {
            int count = _settings.Sensors.Count(s => s.Category == cat);
            if (count > 0)
            {
                _categories.Add(new SidebarCategoryItem
                {
                    Key = cat,
                    Title = cat,
                    Badge = count.ToString()
                });
            }
        }

        _categories.Add(new SidebarCategoryItem
        {
            Key = "__TASKBAR_CFG__",
            Title = "简洁状态栏",
            Badge = string.Empty
        });

        _categories.Add(new SidebarCategoryItem
        {
            Key = "__GENERAL__",
            Title = "外观与常规",
            Badge = string.Empty
        });

        CategoryListBox.ItemsSource = _categories;
        var match = _categories.FirstOrDefault(c => c.Key == currentKey) ?? _categories.First();
        CategoryListBox.SelectedItem = match;
    }

    private void CategoryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryListBox.SelectedItem is not SidebarCategoryItem item)
            return;

        _activeCategoryKey = item.Key;
        SensorPane.Visibility = Visibility.Collapsed;
        TaskbarPane.Visibility = Visibility.Collapsed;
        GeneralPane.Visibility = Visibility.Collapsed;

        if (item.Key == "__GENERAL__")
        {
            PaneTitleText.Text = "外观、刷新率与驱动权限";
            GeneralPane.Visibility = Visibility.Visible;
        }
        else if (item.Key == "__TASKBAR_CFG__")
        {
            PaneTitleText.Text = "简洁状态栏模式与位置";
            TaskbarPane.Visibility = Visibility.Visible;
        }
        else
        {
            PaneTitleText.Text = item.Key switch
            {
                "__FLOATING__" => "毛玻璃浮窗 · 已勾选的传感器",
                "__TASKBAR__" => "简洁状态栏 · 独立勾选的传感器",
                _ => $"{item.Title} 传感器"
            };
            SensorPane.Visibility = Visibility.Visible;
            RefreshSensorList();
        }
    }

    private void RefreshSensorList()
    {
        if (_activeCategoryKey is "__GENERAL__" or "__TASKBAR_CFG__")
            return;

        IEnumerable<SensorItem> query = _settings.Sensors;

        if (_activeCategoryKey == "__FLOATING__")
        {
            query = query.Where(s => s.IsSelected).OrderBy(s => s.SortOrder);
        }
        else if (_activeCategoryKey == "__TASKBAR__")
        {
            query = query.Where(s => s.IsSelectedInTaskbar).OrderBy(s => s.TaskbarSortOrder);
        }
        else
        {
            query = query.Where(s => s.Category == _activeCategoryKey);
            if (_settings.HideZeroSensorsInPicker)
            {
                query = query.Where(s =>
                    s.IsSelected ||
                    s.IsSelectedInTaskbar ||
                    (s.CurrentValue ?? s.InitialValue) is > 0.0001f);
            }
        }

        var keyword = SearchBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(s =>
                s.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                s.OriginalName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                s.HardwareName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                s.SensorType.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        SensorListControl.ItemsSource = query.ToList();
    }

    private void UpdateSelectionSummary()
    {
        int floatCount = _settings.Sensors.Count(s => s.IsSelected);
        int tbCount = _settings.Sensors.Count(s => s.IsSelectedInTaskbar);
        SelectionSummaryText.Text = $"浮窗已选 {floatCount} 项 · 状态栏已选 {tbCount} 项 · 仅按需轮询";

        var floatCat = _categories.FirstOrDefault(c => c.Key == "__FLOATING__");
        if (floatCat != null) floatCat.Badge = floatCount.ToString();

        var tbCat = _categories.FirstOrDefault(c => c.Key == "__TASKBAR__");
        if (tbCat != null) tbCat.Badge = tbCount.ToString();

        CategoryListBox.Items.Refresh();
    }

    private void FloatingCheckBox_Click(object sender, RoutedEventArgs e)
    {
        int maxOrder = _settings.Sensors.Where(s => s.IsSelected).Select(s => s.SortOrder).DefaultIfEmpty(-1).Max();
        if (sender is FrameworkElement { DataContext: SensorItem item } && item.IsSelected && item.SortOrder <= 0)
            item.SortOrder = maxOrder + 1;

        UpdateSelectionSummary();
        if (_activeCategoryKey == "__FLOATING__")
            RefreshSensorList();
    }

    private void TaskbarCheckBox_Click(object sender, RoutedEventArgs e)
    {
        int maxOrder = _settings.Sensors.Where(s => s.IsSelectedInTaskbar).Select(s => s.TaskbarSortOrder).DefaultIfEmpty(-1).Max();
        if (sender is FrameworkElement { DataContext: SensorItem item } && item.IsSelectedInTaskbar && item.TaskbarSortOrder <= 0)
            item.TaskbarSortOrder = maxOrder + 1;

        UpdateSelectionSummary();
        if (_activeCategoryKey == "__TASKBAR__")
            RefreshSensorList();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: SensorItem target }) return;
        MoveSensor(target, -1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: SensorItem target }) return;
        MoveSensor(target, +1);
    }

    private void MoveSensor(SensorItem target, int delta)
    {
        if (_activeCategoryKey == "__TASKBAR__")
        {
            var ordered = _settings.Sensors.Where(s => s.IsSelectedInTaskbar).OrderBy(s => s.TaskbarSortOrder).ToList();
            for (int i = 0; i < ordered.Count; i++) ordered[i].TaskbarSortOrder = i;

            int index = ordered.IndexOf(target);
            int swapIndex = index + delta;
            if (index < 0 || swapIndex < 0 || swapIndex >= ordered.Count) return;

            (ordered[index].TaskbarSortOrder, ordered[swapIndex].TaskbarSortOrder) =
                (ordered[swapIndex].TaskbarSortOrder, ordered[index].TaskbarSortOrder);
        }
        else
        {
            var ordered = _settings.Sensors.Where(s => s.IsSelected).OrderBy(s => s.SortOrder).ToList();
            for (int i = 0; i < ordered.Count; i++) ordered[i].SortOrder = i;

            int index = ordered.IndexOf(target);
            int swapIndex = index + delta;
            if (index < 0 || swapIndex < 0 || swapIndex >= ordered.Count) return;

            (ordered[index].SortOrder, ordered[swapIndex].SortOrder) =
                (ordered[swapIndex].SortOrder, ordered[index].SortOrder);
        }

        RefreshSensorList();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitializing) RefreshSensorList();
    }

    private void HideZeroCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.HideZeroSensorsInPicker = HideZeroCheckBox.IsChecked == true;
        RefreshSensorList();
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e)
    {
        RescanButton.IsEnabled = false;
        RescanButton.Content = "扫描中...";
        try
        {
            var rescanned = await _monitor.PerformFullDiscoveryAsync(_settings.Sensors);
            _settings.Sensors = rescanned;
            _settings.HasCompletedInitialScan = true;
            _settings.LastScanHadPawnIO = Win32Helper.IsPawnIOInstalled();
            _settings.LastFullScanUtc = DateTime.UtcNow;
            SettingsService.Save(_settings);

            RebuildSidebarCategories();
            RefreshSensorList();
            UpdateSelectionSummary();
        }
        finally
        {
            RescanButton.Content = "重新扫描硬件";
            RescanButton.IsEnabled = true;
        }
    }

    private void SelectDisplayModeRadio(DisplayLayoutMode mode)
    {
        switch (mode)
        {
            case DisplayLayoutMode.TaskbarOnly: ModeTaskbarRadio.IsChecked = true; break;
            case DisplayLayoutMode.Both: ModeBothRadio.IsChecked = true; break;
            default: ModeFloatingRadio.IsChecked = true; break;
        }
    }

    private void DisplayModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (sender is System.Windows.Controls.RadioButton { Tag: string tag } &&
            Enum.TryParse<DisplayLayoutMode>(tag, out var mode))
        {
            _settings.DisplayMode = mode;
            _onLiveSettingsChanged();
        }
    }

    private void SelectTaskbarPosRadio(TaskbarPositionPreset preset)
    {
        switch (preset)
        {
            case TaskbarPositionPreset.Left: PosLeftRadio.IsChecked = true; break;
            case TaskbarPositionPreset.CenterLeft: PosCenterLeftRadio.IsChecked = true; break;
            case TaskbarPositionPreset.Custom: PosCustomRadio.IsChecked = true; break;
            default: PosRightRadio.IsChecked = true; break;
        }
    }

    private void TaskbarPosRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (sender is System.Windows.Controls.RadioButton { Tag: string tag } &&
            Enum.TryParse<TaskbarPositionPreset>(tag, out var preset))
        {
            _settings.TaskbarPosition = preset;
            _onLiveSettingsChanged();
        }
    }

    private void TaskbarOffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TaskbarOffsetText != null)
            TaskbarOffsetText.Text = $"{Math.Round(e.NewValue * 100)}%";

        if (_isInitializing) return;
        _settings.TaskbarCustomOffsetPercent = Math.Round(e.NewValue, 3);
        _settings.TaskbarPosition = TaskbarPositionPreset.Custom;
        _isInitializing = true;
        PosCustomRadio.IsChecked = true;
        _isInitializing = false;
        _onLiveSettingsChanged();
    }

    private void TaskbarTwoRowCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.TaskbarTwoRowLayout = TaskbarTwoRowCheckBox.IsChecked == true;
        _onLiveSettingsChanged();
    }

    private void TaskbarFontSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        double rounded = Math.Round(e.NewValue * 2.0) / 2.0;
        if (TaskbarFontText != null)
            TaskbarFontText.Text = $"{rounded:0.0}";

        if (_isInitializing) return;
        _settings.TaskbarFontSize = rounded;
        _onLiveSettingsChanged();
    }

    private void SelectRefreshRadio(int ms)
    {
        switch (ms)
        {
            case 500: Rate500Radio.IsChecked = true; break;
            case 2000: Rate2000Radio.IsChecked = true; break;
            case 3000: Rate3000Radio.IsChecked = true; break;
            case 5000: Rate5000Radio.IsChecked = true; break;
            default: Rate1000Radio.IsChecked = true; break;
        }
    }

    private void RateRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (sender is System.Windows.Controls.RadioButton { Tag: string tag } && int.TryParse(tag, out int ms))
        {
            _settings.RefreshIntervalMs = ms;
            _onLiveSettingsChanged();
        }
    }

    private void SelectThemeRadio(AppThemeMode mode)
    {
        switch (mode)
        {
            case AppThemeMode.Light: ThemeLightRadio.IsChecked = true; break;
            case AppThemeMode.Dark: ThemeDarkRadio.IsChecked = true; break;
            default: ThemeSystemRadio.IsChecked = true; break;
        }
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (sender is System.Windows.Controls.RadioButton { Tag: string tag } &&
            Enum.TryParse<AppThemeMode>(tag, out var mode))
        {
            _settings.ThemeMode = mode;
            _onLiveSettingsChanged();
            Win32Helper.ApplyNativeAlwaysActiveGlass(
                this,
                ThemeService.IsDarkModeActive,
                GlassBackdropMode.Acrylic,
                hideBorder: false);
        }
    }

    private void SelectBackdropRadio(GlassBackdropMode mode)
    {
        if (mode == GlassBackdropMode.Acrylic)
            BackdropAcrylicRadio.IsChecked = true;
        else
            BackdropBlurRadio.IsChecked = true;
    }

    private void BackdropRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (sender is System.Windows.Controls.RadioButton { Tag: string tag } &&
            Enum.TryParse<GlassBackdropMode>(tag, out var mode))
        {
            _settings.BackdropMode = mode;
            _onLiveSettingsChanged();
        }
    }

    private void TopmostCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.IsTopmost = TopmostCheckBox.IsChecked == true;
        _onLiveSettingsChanged();
    }

    private void CompactModeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.IsCompactMode = CompactModeCheckBox.IsChecked == true;
        _onLiveSettingsChanged();
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValueText != null)
            OpacityValueText.Text = $"{Math.Round(e.NewValue * 100)}%";

        if (_isInitializing) return;
        _settings.WindowOpacity = Math.Round(e.NewValue, 2);
        _onLiveSettingsChanged();
    }

    private void RefreshAdminAndDriverSection()
    {
        bool pawnIo = Win32Helper.IsPawnIOInstalled();
        PawnIOStatusText.Text = pawnIo
            ? "PawnIO 传感器驱动：已安装（支持完整 CPU 温度/频率/电压与主板风扇）"
            : "PawnIO 传感器驱动：未安装（CPU 温度/频率/电压将无法读取）";
        InstallPawnIOButton.Visibility = pawnIo ? Visibility.Collapsed : Visibility.Visible;

        bool isAdmin = ElevatedLaunchService.IsRunningAsAdministrator();
        bool taskExists = ElevatedLaunchService.IsSilentTaskRegistered();
        bool autoStart = ElevatedLaunchService.IsAutoStartEnabled();

        AdminStatusText.Text = isAdmin
            ? (taskExists ? "管理员权限：已获取最高权限 · 免 UAC 任务已就绪" : "管理员权限：已获取最高权限（未配置免 UAC 快捷启动）")
            : "管理员权限：当前为普通权限运行";

        AutoStartCheckBox.IsChecked = autoStart;
        InstallSilentTaskButton.IsEnabled = isAdmin;
        RemoveSilentTaskButton.IsEnabled = isAdmin && taskExists;
    }

    private async void InstallPawnIOButton_Click(object sender, RoutedEventArgs e)
    {
        InstallPawnIOButton.IsEnabled = false;
        InstallPawnIOButton.Content = "安装中...";
        var (success, message) = await Win32Helper.InstallPawnIOViaWingetAsync();
        ElevatedTaskFeedbackText.Text = message;
        InstallPawnIOButton.Content = "一键安装 PawnIO 驱动";
        InstallPawnIOButton.IsEnabled = true;
        RefreshAdminAndDriverSection();

        if (success)
        {
            RescanButton_Click(sender, e);
        }
    }

    private void InstallSilentTaskButton_Click(object sender, RoutedEventArgs e)
    {
        var (success, message) = ElevatedLaunchService.InstallSilentTask(
            enableAutoStart: AutoStartCheckBox.IsChecked == true,
            createDesktopShortcut: true);

        ElevatedTaskFeedbackText.Text = message;
        if (success) RefreshAdminAndDriverSection();
    }

    private void RemoveSilentTaskButton_Click(object sender, RoutedEventArgs e)
    {
        var (_, message) = ElevatedLaunchService.RemoveSilentTask();
        ElevatedTaskFeedbackText.Text = message;
        RefreshAdminAndDriverSection();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void DoneButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
