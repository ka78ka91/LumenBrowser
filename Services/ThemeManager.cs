using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace LumenBrowser;

/// <summary>
/// 亮/暗主题调色板。切换时把画刷写入 Application 资源，界面通过 DynamicResource 自动跟随。
/// </summary>
public sealed class ThemeManager
{
    public bool IsDark { get; private set; }

    public event Action<bool>? Changed;

    private static readonly Dictionary<string, Color> Light = new()
    {
        ["WindowBorderBrush"] = Color.FromRgb(0xDD, 0xDE, 0xE1),
        ["ChromeBackgroundBrush"] = Color.FromRgb(0xF1, 0xF2, 0xF4),
        ["ContentBackgroundBrush"] = Color.FromRgb(0xFF, 0xFF, 0xFF),
        ["TabSelectedBrush"] = Color.FromRgb(0xFF, 0xFF, 0xFF),
        ["TabHoverBrush"] = Color.FromRgb(0xE5, 0xE6, 0xE9),
        ["TabInactiveBrush"] = Color.FromArgb(0x00, 0x00, 0x00, 0x00),
        ["ControlHoverBrush"] = Color.FromRgb(0xE4, 0xE5, 0xE8),
        ["ControlPressedBrush"] = Color.FromRgb(0xD5, 0xD7, 0xDA),
        ["TextPrimaryBrush"] = Color.FromRgb(0x1F, 0x20, 0x22),
        ["TextSecondaryBrush"] = Color.FromRgb(0x63, 0x66, 0x6B),
        ["TextTertiaryBrush"] = Color.FromRgb(0x8B, 0x8F, 0x95),
        ["AddressBarBrush"] = Color.FromRgb(0xE6, 0xE7, 0xEA),
        ["AddressBarBorderBrush"] = Color.FromRgb(0xD9, 0xDA, 0xDE),
        ["AccentBrush"] = Color.FromRgb(0x2F, 0x7B, 0xF6),
        ["AccentSoftBrush"] = Color.FromRgb(0xE8, 0xF0, 0xFE),
        ["SeparatorBrush"] = Color.FromRgb(0xE2, 0xE3, 0xE6),
        ["DangerBrush"] = Color.FromRgb(0xE8, 0x11, 0x23),
        ["MenuBackgroundBrush"] = Color.FromRgb(0xFB, 0xFB, 0xFC),
        ["DownloadBarBrush"] = Color.FromRgb(0xF7, 0xF8, 0xFA),
        ["IconMutedBrush"] = Color.FromRgb(0x7A, 0x7E, 0x84),
    };

    private static readonly Dictionary<string, Color> Dark = new()
    {
        ["WindowBorderBrush"] = Color.FromRgb(0x2C, 0x2F, 0x33),
        ["ChromeBackgroundBrush"] = Color.FromRgb(0x1F, 0x21, 0x24),
        ["ContentBackgroundBrush"] = Color.FromRgb(0x1B, 0x1B, 0x1B),
        ["TabSelectedBrush"] = Color.FromRgb(0x34, 0x37, 0x3B),
        ["TabHoverBrush"] = Color.FromRgb(0x2A, 0x2D, 0x31),
        ["TabInactiveBrush"] = Color.FromArgb(0x00, 0x00, 0x00, 0x00),
        ["ControlHoverBrush"] = Color.FromRgb(0x2E, 0x31, 0x35),
        ["ControlPressedBrush"] = Color.FromRgb(0x3A, 0x3D, 0x42),
        ["TextPrimaryBrush"] = Color.FromRgb(0xF0, 0xF1, 0xF3),
        ["TextSecondaryBrush"] = Color.FromRgb(0xA6, 0xAB, 0xB2),
        ["TextTertiaryBrush"] = Color.FromRgb(0x84, 0x89, 0x90),
        ["AddressBarBrush"] = Color.FromRgb(0x2B, 0x2E, 0x32),
        ["AddressBarBorderBrush"] = Color.FromRgb(0x3B, 0x3F, 0x44),
        ["AccentBrush"] = Color.FromRgb(0x5B, 0x9C, 0xFF),
        ["AccentSoftBrush"] = Color.FromRgb(0x24, 0x32, 0x48),
        ["SeparatorBrush"] = Color.FromRgb(0x2F, 0x32, 0x36),
        ["DangerBrush"] = Color.FromRgb(0xC4, 0x2B, 0x1C),
        ["MenuBackgroundBrush"] = Color.FromRgb(0x27, 0x2A, 0x2E),
        ["DownloadBarBrush"] = Color.FromRgb(0x26, 0x29, 0x2D),
        ["IconMutedBrush"] = Color.FromRgb(0x9A, 0x9F, 0xA6),
    };

    public void Apply(bool dark, bool force = false)
    {
        if (!force && dark == IsDark) return;
        IsDark = dark;

        var palette = dark ? Dark : Light;
        var res = Application.Current.Resources;
        foreach (var (key, color) in palette)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            res[key] = brush;
        }

        Changed?.Invoke(dark);
    }

    public Color ContentBackground => IsDark
        ? Color.FromRgb(0x1B, 0x1B, 0x1B)
        : Colors.White;

    public static bool IsSystemDark()
    {
        try
        {
            var v = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);
            if (v is int i) return i == 0;
        }
        catch
        {
            // 读取失败按亮色处理
        }
        return false;
    }
}
