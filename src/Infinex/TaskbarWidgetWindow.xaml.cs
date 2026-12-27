using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Infinex.Models;
using Infinex.Services;

namespace Infinex;

public partial class TaskbarWidgetWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ObservableCollection<SensorItem> _taskbarSensors = new();
    private readonly DispatcherTimer _dockWatchdog = new();
    private readonly Action _onPositionChangedByDrag;

    private bool _isDragging;
    private double _dragStartScreenX;
    private double _dragStartWindowLeft;

    public TaskbarWidgetWindow(AppSettings settings, Action onPositionChangedByDrag)
    {
        InitializeComponent();
        _settings = settings;
        _onPositionChangedByDrag = onPositionChangedByDrag;

        SingleRowItems.ItemsSource = _taskbarSensors;
        TwoRowItems.ItemsSource = _taskbarSensors;

        _dockWatchdog.Interval = TimeSpan.FromMilliseconds(1200);
        _dockWatchdog.Tick += DockWatchdog_Tick;

        SourceInitialized += (_, _) =>
        {
            Win32Helper.ConfigureAsTaskbarToolWindow(this);
            UpdateLayoutAndPosition();
            Win32Helper.SetTopmost(this, true, activate: false);
        };

        SizeChanged += (_, _) =>
        {
            if (!_isDragging)
                RepositionOnTaskbar();
        };

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                UpdateLayoutAndPosition();
                Win32Helper.SetTopmost(this, true, activate: false);
                _dockWatchdog.Start();
            }
            else
            {
                _dockWatchdog.Stop();
            }
        };
    }

    public void RefreshItems()
    {
        _taskbarSensors.Clear();
        var items = _settings.Sensors
            .Where(s => s.IsSelectedInTaskbar)
            .OrderBy(s => s.TaskbarSortOrder)
            .ToList();

        foreach (var item in items)
            _taskbarSensors.Add(item);

        bool hasItems = items.Count > 0;
        EmptyHintText.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;

        if (_settings.TaskbarTwoRowLayout && items.Count > 1)
        {
            SingleRowItems.Visibility = Visibility.Collapsed;
            TwoRowItems.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            FontSize = Math.Clamp(_settings.TaskbarFontSize - 1.0, 9.5, 13.0);
        }
        else
        {
            TwoRowItems.Visibility = Visibility.Collapsed;
            SingleRowItems.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            FontSize = Math.Clamp(_settings.TaskbarFontSize, 10.0, 14.0);
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RepositionOnTaskbar);
    }

    public void UpdateLayoutAndPosition()
    {
        RefreshItems();
        RepositionOnTaskbar();
    }

    public void RepositionOnTaskbar()
    {
        if (!Win32Helper.TryGetTaskbarGeometry(out var tbRect, out var trayRect))
            return;

        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        double tbLeft = tbRect.Left / scaleX;
        double tbTop = tbRect.Top / scaleY;
        double tbWidth = tbRect.Width / scaleX;
        double tbHeight = tbRect.Height / scaleY;

        double trayLeft = trayRect.Width > 0 ? trayRect.Left / scaleX : (tbLeft + tbWidth - 180);

        Height = Math.Max(28, tbHeight);
        Top = tbTop;

        double w = ActualWidth > 10 ? ActualWidth : 240;
        double minLeft = tbLeft + 8;
        double maxLeft = Math.Max(minLeft, tbLeft + tbWidth - w - 8);

        double targetLeft = _settings.TaskbarPosition switch
        {
            TaskbarPositionPreset.Left => tbLeft + 14,
            TaskbarPositionPreset.CenterLeft => tbLeft + tbWidth * 0.22,
            TaskbarPositionPreset.Right => trayLeft - w - 12,
            TaskbarPositionPreset.Custom => tbLeft + Math.Max(0, tbWidth - w) * Math.Clamp(_settings.TaskbarCustomOffsetPercent, 0.0, 1.0),
            _ => trayLeft - w - 12
        };

        Left = Math.Clamp(targetLeft, minLeft, maxLeft);
    }

    private void DockWatchdog_Tick(object? sender, EventArgs e)
    {
        if (IsVisible && !_isDragging)
        {
            RepositionOnTaskbar();
            Win32Helper.SetTopmost(this, true, activate: false);
        }
    }

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        _isDragging = true;
        _dragStartScreenX = PointToScreen(e.GetPosition(this)).X;
        _dragStartWindowLeft = Left;
        CaptureMouse();
        e.Handled = true;
    }

    private void Window_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging || e.LeftButton != MouseButtonState.Pressed) return;

        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;

        double currentScreenX = PointToScreen(e.GetPosition(this)).X;
        double deltaDipX = (currentScreenX - _dragStartScreenX) / scaleX;

        if (Win32Helper.TryGetTaskbarGeometry(out var tbRect, out _))
        {
            double tbLeft = tbRect.Left / scaleX;
            double tbWidth = tbRect.Width / scaleX;
            double minLeft = tbLeft + 4;
            double maxLeft = Math.Max(minLeft, tbLeft + tbWidth - ActualWidth - 4);
            Left = Math.Clamp(_dragStartWindowLeft + deltaDipX, minLeft, maxLeft);
        }
        else
        {
            Left = _dragStartWindowLeft + deltaDipX;
        }
    }

    private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();

        if (Win32Helper.TryGetTaskbarGeometry(out var tbRect, out _))
        {
            var source = PresentationSource.FromVisual(this);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double tbLeft = tbRect.Left / scaleX;
            double tbWidth = tbRect.Width / scaleX;
            double usable = Math.Max(1.0, tbWidth - ActualWidth);

            _settings.TaskbarPosition = TaskbarPositionPreset.Custom;
            _settings.TaskbarCustomOffsetPercent = Math.Clamp((Left - tbLeft) / usable, 0.0, 1.0);
            _onPositionChangedByDrag();
        }
    }
}
