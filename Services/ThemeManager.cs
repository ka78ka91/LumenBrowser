using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace LumenBrowser;

/// <summary>
/// 亮/暗主题：合并 Themes/Lumen.Light.xaml 与 Lumen.Dark.xaml（语义 token 字典），
/// 界面通过 DynamicResource 自动跟随。沿用原 Apply(bool) 对外签名。
/// </summary>
public sealed class ThemeManager
{
    public bool IsDark { get; private set; }

    public event Action<bool>? Changed;

    private ResourceDictionary? _current;

    public void Apply(bool dark, bool force = false)
    {
        if (!force && dark == IsDark) return;
        IsDark = dark;

        var source = new Uri($"pack://application:,,,/Themes/Lumen.{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute);
        if (_current != null && _current.Source == source) return;

        var res = Application.Current.Resources;
        if (_current != null) res.MergedDictionaries.Remove(_current);
        _current = new ResourceDictionary { Source = source };
        res.MergedDictionaries.Add(_current);

        Changed?.Invoke(dark);
    }

    /// <summary>网页区底色（bg.surface），供 WebView2 DefaultBackgroundColor 使用。</summary>
    public Color ContentBackground =>
        (Application.Current.TryFindResource("Lm.Bg.SurfaceBrush") as SolidColorBrush)?.Color
            ?? Colors.White;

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
