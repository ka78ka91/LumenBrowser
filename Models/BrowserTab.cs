using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;

namespace LumenBrowser;

public sealed class BrowserTab : INotifyPropertyChanged
{
    private static readonly ImageSource? DefaultIcon =
        IconHelper.Glyph("\uE774", 15, new SolidColorBrush(Color.FromRgb(0x8A, 0x8F, 0x96)));

    private string _title = "新标签页";
    private string _url = "";
    private ImageSource? _favicon = DefaultIcon;
    private bool _isLoading;
    private bool _canGoBack;
    private bool _canGoForward;
    private bool _isNewTabPage = true;

    public WebView2 View { get; set; } = null!;
    public Grid Container { get; set; } = null!;

    /// <summary>该标签页是否还停留在新标签页（about:blank 的本地页面）。</summary>
    public bool IsNewTabPage
    {
        get => _isNewTabPage;
        set => Set(ref _isNewTabPage, value);
    }

    public string Title
    {
        get => _title;
        set => Set(ref _title, string.IsNullOrWhiteSpace(value) ? "新标签页" : value.Trim());
    }

    public string Url
    {
        get => _url;
        set => Set(ref _url, value ?? "");
    }

    public ImageSource? Favicon
    {
        get => _favicon;
        set => Set(ref _favicon, value ?? DefaultIcon);
    }

    public bool IsLoading
    {
        get => _isLoading;
        set => Set(ref _isLoading, value);
    }

    public bool CanGoBack
    {
        get => _canGoBack;
        set => Set(ref _canGoBack, value);
    }

    public bool CanGoForward
    {
        get => _canGoForward;
        set => Set(ref _canGoForward, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
