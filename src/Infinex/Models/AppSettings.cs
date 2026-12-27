using System.Text.Json.Serialization;

namespace Infinex.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppThemeMode
{
    System,
    Light,
    Dark
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GlassBackdropMode
{
    Acrylic,
    Mica,
    BlurBehind // Backwards-compatible alias mapped to Mica
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DisplayLayoutMode
{
    FloatingOnly,
    TaskbarOnly,
    Both
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TaskbarPositionPreset
{
    Left,
    CenterLeft,
    Right,
    Custom
}

public class AppSettings
{
    public int RefreshIntervalMs { get; set; } = 1000;
    public bool IsTopmost { get; set; } = true;
    public bool IsCompactMode { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    /// <summary>
    /// Subtle overlay tint over native Windows 11 Acrylic blur (0.04 = crystal clear glass, 0.75 = smoky glass).
    /// </summary>
    public double WindowOpacity { get; set; } = 0.22;

    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public GlassBackdropMode BackdropMode { get; set; } = GlassBackdropMode.Acrylic;

    public DisplayLayoutMode DisplayMode { get; set; } = DisplayLayoutMode.FloatingOnly;
    public TaskbarPositionPreset TaskbarPosition { get; set; } = TaskbarPositionPreset.Right;
    public double TaskbarCustomOffsetPercent { get; set; } = 0.72;
    public bool TaskbarTwoRowLayout { get; set; } = false;
    public double TaskbarFontSize { get; set; } = 11.5;

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 300;
    public double WindowHeight { get; set; } = 420;

    public bool HasCompletedInitialScan { get; set; } = false;
    public bool LastScanHadPawnIO { get; set; } = false;
    public DateTime? LastFullScanUtc { get; set; }
    public bool HideZeroSensorsInPicker { get; set; } = true;

    public List<SensorItem> Sensors { get; set; } = new();
}
