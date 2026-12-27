using System.Windows;
using System.Windows.Media;
using Infinex.Models;
using Microsoft.Win32;

namespace Infinex.Services;

/// <summary>
/// Manages macOS-inspired translucent glass vibrancy & restrained Light/Dark tokens.
/// </summary>
public static class ThemeService
{
    public static bool IsDarkModeActive { get; private set; }

    public static bool DetectSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int intVal)
                return intVal == 0;
        }
        catch { }

        return true;
    }

    public static bool ResolveIsDark(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => DetectSystemDarkMode()
    };

    public static void ApplyTheme(AppThemeMode mode, double glassTintOpacity = 0.36)
    {
        var isDark = ResolveIsDark(mode);
        IsDarkModeActive = isDark;

        var res = System.Windows.Application.Current.Resources;
        byte tintAlpha = (byte)Math.Round(Math.Clamp(glassTintOpacity, 0.05, 0.85) * 255.0);

        if (isDark)
        {
            // Pure translucent dark frosted glass tint for MainWindow
            SetBrush(res, "GlassTintBrush", System.Windows.Media.Color.FromArgb(tintAlpha, 18, 18, 22));
            SetBrush(res, "GlassEdgeBrush", "#18FFFFFF");

            // Settings window refined dark palette
            SetBrush(res, "WindowBgBrush", "#CC1A1A1E");
            SetBrush(res, "SurfaceBgBrush", "#99242428");
            SetBrush(res, "CardBgBrush", "#662C2C32");
            SetBrush(res, "CardHoverBrush", "#993A3A40");
            SetBrush(res, "SubtleFillBrush", "#16FFFFFF");
            SetBrush(res, "DividerBrush", "#14FFFFFF");
            SetBrush(res, "CardBorderBrush", "#16FFFFFF");

            SetBrush(res, "PrimaryTextBrush", "#F7F7FA");
            SetBrush(res, "SecondaryTextBrush", "#B4B4BE");
            SetBrush(res, "MutedTextBrush", "#7C7C86");

            SetBrush(res, "AccentBrush", "#0A84FF");
            SetBrush(res, "AccentSoftBrush", "#2A0A84FF");
            SetBrush(res, "RingTrackBrush", "#24FFFFFF");

            SetBrush(res, "WarnBrush", "#FF9F0A");
            SetBrush(res, "DangerBrush", "#FF453A");
            SetBrush(res, "OnlineDotBrush", "#30D158");
            SetBrush(res, "InputBgBrush", "#24FFFFFF");
            SetBrush(res, "SidebarBgBrush", "#7A141418");
        }
        else
        {
            // Pure translucent light frosted glass tint for MainWindow
            SetBrush(res, "GlassTintBrush", System.Windows.Media.Color.FromArgb(tintAlpha, 250, 250, 252));
            SetBrush(res, "GlassEdgeBrush", "#55FFFFFF");

            // Settings window refined light palette
            SetBrush(res, "WindowBgBrush", "#D8F6F6F9");
            SetBrush(res, "SurfaceBgBrush", "#B8FAFAFC");
            SetBrush(res, "CardBgBrush", "#99FFFFFF");
            SetBrush(res, "CardHoverBrush", "#CCF2F2F7");
            SetBrush(res, "SubtleFillBrush", "#0D000000");
            SetBrush(res, "DividerBrush", "#10000000");
            SetBrush(res, "CardBorderBrush", "#12000000");

            SetBrush(res, "PrimaryTextBrush", "#161618");
            SetBrush(res, "SecondaryTextBrush", "#58585E");
            SetBrush(res, "MutedTextBrush", "#86868C");

            SetBrush(res, "AccentBrush", "#0071E3");
            SetBrush(res, "AccentSoftBrush", "#1C0071E3");
            SetBrush(res, "RingTrackBrush", "#18000000");

            SetBrush(res, "WarnBrush", "#D97706");
            SetBrush(res, "DangerBrush", "#DC2626");
            SetBrush(res, "OnlineDotBrush", "#28CD41");
            SetBrush(res, "InputBgBrush", "#CCFFFFFF");
            SetBrush(res, "SidebarBgBrush", "#8CEAEAEF");
        }
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hexColor)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hexColor);
        SetBrush(resources, key, color);
    }

    private static void SetBrush(ResourceDictionary resources, string key, System.Windows.Media.Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }
}
