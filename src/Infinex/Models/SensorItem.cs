using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Infinex.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SensorDisplayMode
{
    Value,
    Ring
}

public class SensorItem : INotifyPropertyChanged
{
    private string? _customName;
    private string? _taskbarCustomName;
    private bool _isSelected;
    private bool _isSelectedInTaskbar;
    private SensorDisplayMode _displayMode = SensorDisplayMode.Value;
    private int _sortOrder;
    private int _taskbarSortOrder;
    private float? _currentValue;
    private string _formattedValue = "--";
    private string _subCaption = string.Empty;
    private double _normalizedPercent;
    private int _severityLevel; // 0 = normal, 1 = elevated/warm, 2 = high/hot

    public string Id { get; set; } = string.Empty;
    public string HardwareId { get; set; } = string.Empty;
    public string HardwareName { get; set; } = string.Empty;
    public string HardwareType { get; set; } = string.Empty;
    public string Category { get; set; } = "其他";
    public string OriginalName { get; set; } = string.Empty;
    public string SensorType { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public bool SupportsRing { get; set; }
    public float? InitialValue { get; set; }

    public string? CustomName
    {
        get => _customName;
        set
        {
            if (_customName != value)
            {
                _customName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(TaskbarDisplayName));
            }
        }
    }

    public string? TaskbarCustomName
    {
        get => _taskbarCustomName;
        set
        {
            if (_taskbarCustomName != value)
            {
                _taskbarCustomName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TaskbarDisplayName));
            }
        }
    }

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(CustomName) ? OriginalName : CustomName.Trim();

    [JsonIgnore]
    public string TaskbarDisplayName =>
        !string.IsNullOrWhiteSpace(TaskbarCustomName) ? TaskbarCustomName.Trim() : DisplayName;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsSelectedInTaskbar
    {
        get => _isSelectedInTaskbar;
        set
        {
            if (_isSelectedInTaskbar != value)
            {
                _isSelectedInTaskbar = value;
                OnPropertyChanged();
            }
        }
    }

    public SensorDisplayMode DisplayMode
    {
        get => SupportsRing ? _displayMode : SensorDisplayMode.Value;
        set
        {
            var effective = SupportsRing ? value : SensorDisplayMode.Value;
            if (_displayMode != effective)
            {
                _displayMode = effective;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRingMode));
                OnPropertyChanged(nameof(IsValueMode));
            }
        }
    }

    [JsonIgnore]
    public bool IsRingMode
    {
        get => DisplayMode == SensorDisplayMode.Ring;
        set
        {
            if (value && SupportsRing) DisplayMode = SensorDisplayMode.Ring;
        }
    }

    [JsonIgnore]
    public bool IsValueMode
    {
        get => DisplayMode == SensorDisplayMode.Value;
        set
        {
            if (value) DisplayMode = SensorDisplayMode.Value;
        }
    }

    public int SortOrder
    {
        get => _sortOrder;
        set
        {
            if (_sortOrder != value)
            {
                _sortOrder = value;
                OnPropertyChanged();
            }
        }
    }

    public int TaskbarSortOrder
    {
        get => _taskbarSortOrder;
        set
        {
            if (_taskbarSortOrder != value)
            {
                _taskbarSortOrder = value;
                OnPropertyChanged();
            }
        }
    }

    [JsonIgnore]
    public float? CurrentValue
    {
        get => _currentValue;
        set
        {
            if (_currentValue != value)
            {
                _currentValue = value;
                OnPropertyChanged();
            }
        }
    }

    [JsonIgnore]
    public string FormattedValue
    {
        get => _formattedValue;
        set
        {
            if (_formattedValue != value)
            {
                _formattedValue = value;
                OnPropertyChanged();
            }
        }
    }

    [JsonIgnore]
    public string SubCaption
    {
        get => _subCaption;
        set
        {
            if (_subCaption != value)
            {
                _subCaption = value;
                OnPropertyChanged();
            }
        }
    }

    [JsonIgnore]
    public double NormalizedPercent
    {
        get => _normalizedPercent;
        set
        {
            if (Math.Abs(_normalizedPercent - value) > 0.01)
            {
                _normalizedPercent = value;
                OnPropertyChanged();
            }
        }
    }

    [JsonIgnore]
    public int SeverityLevel
    {
        get => _severityLevel;
        set
        {
            if (_severityLevel != value)
            {
                _severityLevel = value;
                OnPropertyChanged();
            }
        }
    }

    [JsonIgnore]
    public string InitialValuePreview => FormatSensorValue(InitialValue, SensorType, Unit);

    public void UpdateLiveValue(float? value)
    {
        CurrentValue = value;
        FormattedValue = FormatSensorValue(value, SensorType, Unit);

        if (value.HasValue)
        {
            var v = value.Value;
            if (SupportsRing)
            {
                NormalizedPercent = Math.Clamp(v, 0, 100);
                SeverityLevel = v >= 92 ? 2 : (v >= 80 ? 1 : 0);
            }
            else if (SensorType == "Temperature")
            {
                SeverityLevel = v >= 90 ? 2 : (v >= 78 ? 1 : 0);
            }
            else
            {
                SeverityLevel = 0;
            }
        }
        else
        {
            NormalizedPercent = 0;
            SeverityLevel = 0;
        }
    }

    public static string FormatSensorValue(float? value, string sensorType, string unit)
    {
        if (!value.HasValue || float.IsNaN(value.Value) || float.IsInfinity(value.Value))
            return "--";

        var v = value.Value;
        return sensorType switch
        {
            "Temperature" => $"{v:F0} °C",
            "Load" or "Control" or "Level" => $"{v:F0}%",
            "Clock" => v >= 1000f ? $"{v / 1000f:F2} GHz" : $"{v:F0} MHz",
            "Voltage" => $"{v:F3} V",
            "Power" => v >= 100f ? $"{v:F0} W" : $"{v:F1} W",
            "Fan" => $"{v:F0} RPM",
            "Data" => $"{v:F1} GB",
            "SmallData" => v >= 1024f ? $"{v / 1024f:F2} GB" : $"{v:F0} MB",
            "Throughput" => FormatThroughput(v),
            "Current" => $"{v:F2} A",
            "Frequency" => $"{v:F0} Hz",
            "Flow" => $"{v:F1} L/h",
            "Factor" => $"{v:F2}",
            _ => string.IsNullOrEmpty(unit) ? $"{v:F1}" : $"{v:F1} {unit}"
        };
    }

    private static string FormatThroughput(float bytesPerSec)
    {
        if (bytesPerSec >= 1024f * 1024f * 1024f)
            return $"{bytesPerSec / (1024f * 1024f * 1024f):F2} GB/s";
        if (bytesPerSec >= 1024f * 1024f)
            return $"{bytesPerSec / (1024f * 1024f):F1} MB/s";
        if (bytesPerSec >= 1024f)
            return $"{bytesPerSec / 1024f:F0} KB/s";
        return $"{bytesPerSec:F0} B/s";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
