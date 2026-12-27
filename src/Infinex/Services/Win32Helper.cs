using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Infinex.Models;
using Microsoft.Win32;

namespace Infinex.Services;

/// <summary>
/// Native Windows 11 DWM & User32 interop:
/// - Official Windows 11 DWMWA_SYSTEMBACKDROP_TYPE (Acrylic / Mica) kept PERMANENTLY active
///   across focus changes via WM_NCACTIVATE override (never dims or turns gray when unfocused!)
/// - Frameless edge-to-edge native rounded corners & resize hit-testing
/// - Non-focus-stealing topmost Z-order enforcement over games & Windows taskbar
/// - Taskbar (Shell_TrayWnd / TrayNotifyWnd) geometry discovery & PawnIO driver helper
/// </summary>
public static class Win32Helper
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint LWA_ALPHA = 0x00000002;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_MAINWINDOW = 2;      // Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic frosted glass
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    public const int WM_NCCALCSIZE = 0x0083;
    public const int WM_NCHITTEST = 0x0084;
    public const int WM_NCACTIVATE = 0x0086;
    public const int WM_HOTKEY = 0x0312;

    public const int HTCLIENT = 1;
    public const int HTLEFT = 10;
    public const int HTRIGHT = 11;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15;
    public const int HTBOTTOMLEFT = 16;
    public const int HTBOTTOMRIGHT = 17;

    public const int HOTKEY_ID_TOGGLE_CLICKTHROUGH = 0x4946;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint VK_T = 0x54;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr DefWindowProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    /// <summary>
    /// Applies official Windows 11 native Acrylic / Mica backdrop with transparent WPF composition target
    /// and forces active backdrop state via DefWindowProc(WM_NCACTIVATE, TRUE).
    /// Pair with WM_NCACTIVATE hook in WndProc so DWM never drops blur when clicking other windows.
    /// </summary>
    public static void ApplyNativeAlwaysActiveGlass(
        Window window,
        bool isDark,
        GlassBackdropMode backdropMode = GlassBackdropMode.Acrylic,
        bool hideBorder = true)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        // 1. Ensure WPF DirectX composition surface itself is transparent (NOT opaque black!)
        var source = HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget != null)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        // 2. Extend DWM glass sheet across entire client area
        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

        // 3. Dark/Light harmony, native rounded corners, and clean border
        int darkValue = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkValue, sizeof(int));

        int cornerPreference = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPreference, sizeof(int));

        int borderColor = hideBorder
            ? DWMWA_COLOR_NONE
            : (isDark ? 0x0038383C : 0x00DCDCE0);
        _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

        // 4. Official Windows 11 Acrylic (DWMSBT_TRANSIENTWINDOW) or Mica (DWMSBT_MAINWINDOW)
        int backdrop = backdropMode == GlassBackdropMode.Acrylic
            ? DWMSBT_TRANSIENTWINDOW
            : DWMSBT_MAINWINDOW;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

        // 5. Immediately tell DWM the non-client frame is ACTIVE so Acrylic starts blurred immediately
        _ = DefWindowProc(hwnd, WM_NCACTIVATE, new IntPtr(1), new IntPtr(-1));
        _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Computes native resize border hit-test (7px outer frame) without WindowChrome interference.
    /// </summary>
    public static int HitTestResizeBorder(IntPtr hwnd, IntPtr lParam, int borderPx = 8)
    {
        if (!GetWindowRect(hwnd, out var rect))
            return HTCLIENT;

        int raw = unchecked((int)lParam.ToInt64());
        int x = (short)(raw & 0xFFFF);
        int y = (short)((raw >> 16) & 0xFFFF);

        bool left = x >= rect.Left && x < rect.Left + borderPx;
        bool right = x <= rect.Right && x > rect.Right - borderPx;
        bool top = y >= rect.Top && y < rect.Top + borderPx;
        bool bottom = y <= rect.Bottom && y > rect.Bottom - borderPx;

        if (top && left) return HTTOPLEFT;
        if (top && right) return HTTOPRIGHT;
        if (bottom && left) return HTBOTTOMLEFT;
        if (bottom && right) return HTBOTTOMRIGHT;
        if (left) return HTLEFT;
        if (right) return HTRIGHT;
        if (top) return HTTOP;
        if (bottom) return HTBOTTOM;

        return HTCLIENT;
    }

    public static void SetTopmost(Window window, bool topmost, bool activate = false)
    {
        window.Topmost = topmost;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW;
        if (!activate)
            flags |= SWP_NOACTIVATE;

        SetWindowPos(hwnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, flags);
    }

    public static void SetClickThrough(Window window, bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var exStyle = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        if (clickThrough)
        {
            exStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT;
            SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
            SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        }
        else
        {
            exStyle &= ~(WS_EX_TRANSPARENT | WS_EX_LAYERED);
            SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
        }
    }

    public static void ConfigureAsTaskbarToolWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var exStyle = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public static bool TryGetTaskbarGeometry(out RECT taskbarRect, out RECT trayNotifyRect)
    {
        taskbarRect = default;
        trayNotifyRect = default;

        IntPtr trayHwnd = FindWindow("Shell_TrayWnd", null);
        if (trayHwnd == IntPtr.Zero || !GetWindowRect(trayHwnd, out taskbarRect))
            return false;

        IntPtr notifyHwnd = FindWindowEx(trayHwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notifyHwnd != IntPtr.Zero)
        {
            _ = GetWindowRect(notifyHwnd, out trayNotifyRect);
        }

        return taskbarRect.Width > 0 && taskbarRect.Height > 0;
    }

    public static bool IsPawnIOInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            return key != null;
        }
        catch
        {
            return false;
        }
    }

    public static Task<(bool Success, string Message)> InstallPawnIOViaWingetAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "winget.exe",
                    Arguments = "install --id namazso.PawnIO --exact --source winget --accept-source-agreements --accept-package-agreements --silent",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                if (proc == null) return (false, "无法启动 winget。");
                var output = proc.StandardOutput.ReadToEnd();
                var error = proc.StandardError.ReadToEnd();
                proc.WaitForExit(90000);

                if (IsPawnIOInstalled() || proc.ExitCode == 0)
                    return (true, "PawnIO 驱动已就绪，请点击「重新扫描硬件」以读取完整 CPU 与主板数据。");

                return (false, $"安装返回代码 {proc.ExitCode}: {(string.IsNullOrWhiteSpace(error) ? output : error).Trim()}");
            }
            catch (Exception ex)
            {
                return (false, $"安装失败: {ex.Message}");
            }
        });
    }
}
