using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using WinForms = System.Windows.Forms;
using SD = System.Drawing;
using Microsoft.Web.WebView2.Wpf;

namespace LumenBrowser;

public partial class MainWindow : Window
{
    private static CoreWebView2Environment? _env;
    private static Task<CoreWebView2Environment>? _envTask;
    private static string? _newTabHtml;

    private static readonly string UserDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "UserData");

    private const string SearchTemplate = "https://www.bing.com/search?q=";
    private const string HomePage = "https://www.bing.com";

    private readonly ObservableCollection<BrowserTab> _tabs = new();
    private readonly List<(string Url, string Title)> _closedTabs = new();
    private readonly BookmarkStore _bookmarks = new();
    private readonly PasswordStore _passwords = new();
    private readonly TranslationService _translation = new();

    private DispatcherTimer? _progressTimer;
    private bool _isFullScreen;
    private string _downloadPath = "";
    private bool _reallyExit;
    private WinForms.NotifyIcon? _trayIcon;

    // 右键手势与自绘菜单
    private sealed record PageContext(double X, double Y, string Text, string Link, bool Editable);
    private PageContext? _pendingContext;

    // 翻译
    private sealed class TextItem
    {
        [JsonPropertyName("i")] public int Index { get; set; }
        [JsonPropertyName("t")] public string Text { get; set; } = "";
    }
    private bool _translating;

    // 密码填充
    private (string Site, string User, string Pass)? _pendingCredentials;

    // 浮动提示条
    private string _toastMode = "";
    private const string ToastModeTranslation = "translate";
    private const string ToastModePassword = "password";

    public MainWindow()
    {
        Perf.Mark("MainWindow.ctor start");
        // 环境创建（要拉起浏览器进程）与 XAML 解析并行，省下几百毫秒
        _ = GetEnvTask();
        InitializeComponent();
        Perf.Mark("MainWindow.ctor end");

        TabStrip.ItemsSource = _tabs;
        BookmarkList.ItemsSource = _bookmarks.Items;

        App.Theme.Changed += OnThemeChanged;

        Loaded += OnLoaded;
        StateChanged += OnWindowStateChanged;
    }

    // =====================================================================
    // 启动
    // =====================================================================

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Perf.Mark("MainWindow.Loaded");
        FitToWorkArea();
        if (WindowState == WindowState.Maximized) SnapToWorkArea();
        SyncMaxIcon();
        await CreateTabAsync(App.StartupUrl);
    }

    /// <summary>小屏幕/高缩放下避免窗口比工作区还大。</summary>
    private void FitToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        var maxW = work.Width - 24;
        var maxH = work.Height - 24;

        if (Width > maxW) Width = Math.Max(MinWidth, maxW);
        if (Height > maxH) Height = Math.Max(MinHeight, maxH);

        Left = work.Left + (work.Width - Width) / 2;
        Top = work.Top + (work.Height - Height) / 2;
    }

    private static Task<CoreWebView2Environment> GetEnvTask() =>
        _envTask ??= GetEnvironmentAsync();

    private static async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (_env != null) return _env;

        var options = new CoreWebView2EnvironmentOptions
        {
            // 去掉一些与浏览无关的内置服务，启动更快、内存更省
            AdditionalBrowserArguments = "--disable-features=msEdgeShoppingAssistant," +
                                         "msEdgeCollections,msEdgeReadAloud,msEdgeTranslate," +
                                         "EdgeSidebar,msEdgeWebCapture,msEdgeFavorites" +
                                         " --no-first-run --no-default-browser-check" +
                                         " --disable-component-update --disable-background-networking",
        };

        _env = await CoreWebView2Environment.CreateAsync(null, UserDataDir, options);
        return _env;
    }

    private async Task<BrowserTab> CreateTabAsync(string? url, bool select = true)
    {
        Perf.Mark("CreateTabAsync start");
        var wv = new WebView2
        {
            DefaultBackgroundColor = ToDrawingColor(App.Theme.ContentBackground),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var container = new Grid();
        container.Children.Add(wv);
        container.Visibility = select ? Visibility.Visible : Visibility.Collapsed;
        BrowserHost.Children.Add(container);

        var tab = new BrowserTab { View = wv, Container = container };
        _tabs.Add(tab);

        try
        {
            var env = await GetEnvTask();
            Perf.Mark("env ready");
            var ensure = wv.EnsureCoreWebView2Async(env);
            var done = await Task.WhenAny(ensure, Task.Delay(TimeSpan.FromSeconds(20)));
            if (done != ensure)
            {
                // 内核启动卡死（多为用户数据目录被残留进程占用）：重建环境重试一次
                Perf.Mark("webview ensure timeout, retry");
                _env = null; _envTask = null;
                await wv.EnsureCoreWebView2Async(await GetEnvTask());
            }
            Perf.Mark("webview ensured");
        }
        catch (Exception ex)
        {
            tab.Title = "WebView2 初始化失败";
            MessageBox.Show(this,
                "无法初始化 WebView2 内核。\n\n请确认已安装 Microsoft Edge WebView2 Runtime。\n\n" + ex.Message,
                "Lumen", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        if (wv.CoreWebView2 != null)
        {
            await ConfigureTab(tab);
            Perf.Mark("scripts registered");
        }

        if (select)
        {
            TabStrip.SelectedItem = tab;
        }

        if (!string.IsNullOrWhiteSpace(url))
        {
            wv.CoreWebView2?.Navigate(url);
        }
        else
        {
            NavigateNewTabPage(tab);
        }

        return tab;
    }

    private async Task ConfigureTab(BrowserTab tab)
    {
        var core = tab.View.CoreWebView2!;
        var settings = core.Settings;

        // 关掉原生右键菜单：右键拖拽做手势，单击才弹自绘菜单（避免菜单先弹出来挡住手势）
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = true;
        settings.IsStatusBarEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsZoomControlEnabled = true;
        settings.IsSwipeNavigationEnabled = true;
        settings.IsPasswordAutosaveEnabled = true;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsBuiltInErrorPageEnabled = true;

        core.Profile.PreferredColorScheme = App.Theme.IsDark
            ? CoreWebView2PreferredColorScheme.Dark
            : CoreWebView2PreferredColorScheme.Light;

        core.NavigationStarting += (_, e) => OnNavigationStarting(tab, e);
        core.SourceChanged += (_, _) =>
        {
            tab.Url = core.Source ?? "";
            UpdateChromeState();
        };
        core.NavigationCompleted += (_, e) => OnNavigationCompleted(tab, e);
        core.DocumentTitleChanged += (_, _) =>
        {
            tab.Title = core.DocumentTitle;
            UpdateChromeState();
        };
        core.FaviconChanged += async (_, _) => await UpdateFaviconAsync(tab, core);
        core.NewWindowRequested += OnNewWindowRequested;
        core.DownloadStarting += (_, e) => OnDownloadStarting(tab, e);
        core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
        core.WebMessageReceived += (_, e) => OnWebMessage(tab, e);
        core.PermissionRequested += OnPermissionRequested;
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                tab.Title = "内核已退出";
            }
        };

        // 页面内快捷键：WebView2 是子窗口，WPF 收不到它的按键，用脚本桥接回宿主
        // 必须等注册完成再导航，否则页面创建时脚本还没就位
        await core.AddScriptToExecuteOnDocumentCreatedAsync(KeyboardBridgeScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScripts.Gesture);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScripts.Password);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScripts.Translation);
    }

    private static async Task UpdateFaviconAsync(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            await using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null || stream.Length == 0) return;

            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            tab.Favicon = bmp;
        }
        catch
        {
            // 图标拿不到就保留默认
        }
    }

    private void OnNavigationStarting(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
    {
        tab.IsLoading = true;
        tab.IsNewTabPage = string.IsNullOrEmpty(e.Uri) ||
                           e.Uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase) ||
                           e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase);
        if (!tab.IsNewTabPage) tab.Url = e.Uri;

        if (ReferenceEquals(tab, SelectedTab))
        {
            StartProgress();
            UpdateChromeState();
        }
    }

    private void OnNavigationCompleted(BrowserTab tab, CoreWebView2NavigationCompletedEventArgs e)
    {
        Perf.Mark("NavigationCompleted: " + tab.Url);
        var core = tab.View.CoreWebView2;
        tab.IsLoading = false;
        if (core != null)
        {
            tab.CanGoBack = core.CanGoBack;
            tab.CanGoForward = core.CanGoForward;
            if (!string.IsNullOrWhiteSpace(core.DocumentTitle)) tab.Title = core.DocumentTitle;
        }

        if (!e.IsSuccess && !tab.IsNewTabPage)
        {
            tab.Title = e.WebErrorStatus switch
            {
                CoreWebView2WebErrorStatus.HostNameNotResolved => "无法找到该网站",
                CoreWebView2WebErrorStatus.CannotConnect => "无法连接到该网站",
                CoreWebView2WebErrorStatus.Timeout => "连接超时",
                CoreWebView2WebErrorStatus.Disconnected => "网络已断开",
                _ => "页面加载失败",
            };
        }

        if (ReferenceEquals(tab, SelectedTab))
        {
            FinishProgress();
            UpdateChromeState();
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        var uri = e.Uri;
        if (string.IsNullOrWhiteSpace(uri))
        {
            // window.open 后设置 location 的情况
            var deferral = e.GetDeferral();
            var newWindow = e.NewWindow;
            _ = Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    var target = newWindow?.Source;
                    if (!string.IsNullOrWhiteSpace(target)) _ = CreateTabAsync(target);
                }
                finally
                {
                    deferral.Complete();
                }
            });
            return;
        }

        _ = CreateTabAsync(uri);
    }

    private void OnWebMessage(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string msg;
        try { msg = e.TryGetWebMessageAsString() ?? ""; }
        catch { return; }

        if (msg.StartsWith("nav|", StringComparison.Ordinal))
        {
            NavigateIn(tab, msg[4..]);
        }
        else if (msg.StartsWith("search|", StringComparison.Ordinal))
        {
            NavigateIn(tab, SearchTemplate + Uri.EscapeDataString(msg[7..]));
        }
        else if (msg.StartsWith("key|", StringComparison.Ordinal))
        {
            HandleShortcut(msg[4..]);
        }
        else if (msg.StartsWith("gesture|", StringComparison.Ordinal))
        {
            HandleGesture(msg[8..]);
        }
        else if (msg.StartsWith("ctx|", StringComparison.Ordinal))
        {
            StorePageContext(msg[4..]);
        }
        else if (msg == "ctxshow|")
        {
            ShowPageContextMenu();
        }
        else if (msg.StartsWith("pw|", StringComparison.Ordinal))
        {
            HandlePasswordMessage(msg[3..]);
        }
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        // 只放行剪贴板这类无副作用的能力，摄像头/麦克风/定位交给页面提示
        if (e.PermissionKind is CoreWebView2PermissionKind.ClipboardRead)
        {
            e.State = CoreWebView2PermissionState.Allow;
        }
        else if (e.PermissionKind is CoreWebView2PermissionKind.Notifications)
        {
            e.State = CoreWebView2PermissionState.Allow;
        }
    }

    private void TabStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ActivateTab(TabStrip.SelectedItem as BrowserTab);
    }

    private void ActivateTab(BrowserTab? tab)
    {
        if (tab == null) return;

        foreach (var t in _tabs)
        {
            t.Container.Visibility = ReferenceEquals(t, tab) ? Visibility.Visible : Visibility.Collapsed;
        }
        Panel.SetZIndex(tab.Container, 1);

        UpdateChromeState();
        tab.View.Focus();
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTab tab })
        {
            CloseTab(tab);
        }
        e.Handled = true;
    }

    private void CloseTab(BrowserTab? tab = null)
    {
        tab ??= SelectedTab;
        if (tab == null) return;

        if (!string.IsNullOrWhiteSpace(tab.Url) && !tab.IsNewTabPage)
        {
            _closedTabs.Add((tab.Url, tab.Title));
            if (_closedTabs.Count > 25) _closedTabs.RemoveAt(0);
        }

        var index = _tabs.IndexOf(tab);
        var wasSelected = ReferenceEquals(tab, SelectedTab);

        _tabs.Remove(tab);
        BrowserHost.Children.Remove(tab.Container);

        try { tab.View.Dispose(); } catch { }

        if (_tabs.Count == 0)
        {
            _ = CreateTabAsync(null);
            return;
        }

        if (wasSelected)
        {
            TabStrip.SelectedItem = _tabs[Math.Min(index, _tabs.Count - 1)];
        }
    }

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0) return;
        var last = _closedTabs[^1];
        _closedTabs.RemoveAt(_closedTabs.Count - 1);
        _ = CreateTabAsync(last.Url);
    }

    private void TabStrip_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;

        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is BrowserTab tab)
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }

    private void TabStrip_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Zoom(e.Delta > 0 ? 0.1 : -0.1, relative: true);
            e.Handled = true;
            return;
        }

        var sv = FindDescendant<ScrollViewer>(TabStrip);
        sv?.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    // =====================================================================
    // 导航
    // =====================================================================

    private BrowserTab? SelectedTab => TabStrip.SelectedItem as BrowserTab;

    /// <summary>把用户输入变成可导航地址：网址原样、域名补协议、其余走搜索。</summary>
    public static string NormalizeInput(string raw)
    {
        raw = raw.Trim();
        if (raw.Length == 0) return "about:blank";

        if (raw.Contains("://", StringComparison.Ordinal)) return raw;
        if (raw.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("edge:", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }

        if (!raw.Contains(' '))
        {
            var hostPart = raw.Split('/')[0];
            var host = hostPart.Split(':')[0];

            var isLocal = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                          IPAddress.TryParse(host, out _);

            if (isLocal)
            {
                return "http://" + raw;
            }

            var looksLikeDomain = host.Contains('.') &&
                                  host.Split('.').Last().Length >= 2 &&
                                  host.Split('.').All(p => p.Length > 0) &&
                                  !host.EndsWith('.');

            if (looksLikeDomain)
            {
                return "https://" + raw;
            }
        }

        return SearchTemplate + Uri.EscapeDataString(raw);
    }

    private void NavigateIn(BrowserTab? tab, string raw)
    {
        if (tab?.View.CoreWebView2 == null)
        {
            _ = CreateTabAsync(NormalizeInput(raw));
            return;
        }

        tab.View.CoreWebView2.Navigate(NormalizeInput(raw));
        tab.View.Focus();
    }

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddressBox.Text = AddressBox.Text.Trim();

            NavigateIn(SelectedTab, AddressBox.Text);
            SelectedTab?.View.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            SyncAddressFromTab();
            SelectedTab?.View.Focus();
            e.Handled = true;
        }
    }

    private void AddressBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Dispatcher.InvokeAsync(() => AddressBox.SelectAll(), DispatcherPriority.Input);
    }

    private void AddressBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        SyncAddressFromTab();
        UpdatePlaceholder();
    }

    private void AddressBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (AddressBox.IsKeyboardFocusWithin) return;
        e.Handled = true;
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    private void SyncAddressFromTab()
    {
        var tab = SelectedTab;
        if (tab == null) return;

        AddressBox.Text = tab.IsNewTabPage ? "" : tab.Url;
        UpdatePlaceholder();
    }

    /// <summary>占位文字只在有输入内容后消失，聚焦或清空输入都会重新出现。</summary>
    private void UpdatePlaceholder()
    {
        AddressPlaceholder.Visibility = string.IsNullOrEmpty(AddressBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e) => UpdatePlaceholder();

    /// <summary>把当前标签页状态同步到工具条（地址、按钮可用性、安全标识、收藏星）。</summary>
    private void UpdateChromeState()
    {
        var tab = SelectedTab;
        if (tab == null) return;

        BackButton.IsEnabled = tab.CanGoBack;
        ForwardButton.IsEnabled = tab.CanGoForward;
        ReloadIcon.Data = tab.IsLoading ? Icon("x") : Icon("refresh");

        if (!AddressBox.IsKeyboardFocusWithin) SyncAddressFromTab();
        else UpdatePlaceholder();

        if (tab.IsNewTabPage)
        {
            SetSecurityIcon("search", "Lm.Text.SecondaryBrush");
        }
        else if (tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            SetSecurityIcon("lock", "Lm.Text.SecondaryBrush");
        }
        else if (tab.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            SetSecurityIcon("unlock", "Lm.Text.TertiaryBrush");
        }
        else
        {
            SetSecurityIcon("globe", "Lm.Text.SecondaryBrush");
        }

        var starred = !tab.IsNewTabPage && _bookmarks.Contains(tab.Url);
        if (starred)
        {
            StarIcon.Data = null;
            StarIcon.FillData = Icon("star-filled");
        }
        else
        {
            StarIcon.Data = Icon("star");
            StarIcon.FillData = null;
        }
        StarButton.Foreground = (Brush)FindResource(starred
            ? "Lm.Accent.BaseBrush"
            : "Lm.Text.PrimaryBrush");
    }

    // =====================================================================
    // 工具条动作
    // =====================================================================

    private void NewTab_Click(object sender, RoutedEventArgs e) => _ = CreateTabAsync(null);

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTab?.View.CoreWebView2?.CanGoBack == true) SelectedTab.View.CoreWebView2.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTab?.View.CoreWebView2?.CanGoForward == true) SelectedTab.View.CoreWebView2.GoForward();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        var core = SelectedTab?.View.CoreWebView2;
        if (core == null) return;

        if (SelectedTab!.IsLoading) core.Stop();
        else core.Reload();
    }

    private void Home_Click(object sender, RoutedEventArgs e) => NavigateIn(SelectedTab, HomePage);

    private void Star_Click(object sender, RoutedEventArgs e)
    {
        var tab = SelectedTab;
        if (tab == null) return;

        if (tab.IsNewTabPage)
        {
            ToggleBookmarkBar(show: true);
            return;
        }

        if (_bookmarks.Contains(tab.Url))
        {
            _bookmarks.Remove(tab.Url);
        }
        else
        {
            _bookmarks.Add(tab.Title, tab.Url);
            ToggleBookmarkBar(show: true);
        }

        UpdateChromeState();
    }

    private void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && !string.IsNullOrWhiteSpace(url))
        {
            NavigateIn(SelectedTab, url);
        }
    }

    private void Bookmark_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url }) return;

        var menu = new ContextMenu();
        var remove = Mi("移除书签", "trash", "", () =>
        {
            _bookmarks.Remove(url);
            UpdateChromeState();
        });
        menu.Items.Add(remove);

        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void ToggleBookmarkBar(bool? show = null)
    {
        var visible = show ?? BookmarkBar.Visibility != Visibility.Visible;
        BookmarkBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    // =====================================================================
    // 浮动提示条（翻译结果 / 保存密码询问 / 手势说明）
    // =====================================================================

    private void ShowToast(string text, string action = "", string mode = "", string icon = "info")
    {
        ToastText.Text = text;
        ToastAction.Content = action;
        ToastAction.Visibility = string.IsNullOrEmpty(action) ? Visibility.Collapsed : Visibility.Visible;
        ToastIcon.Data = Icon(icon);
        ToastIcon.FillData = Icon(icon + ".Fill");
        _toastMode = mode;

        ToastPopup.HorizontalOffset = Math.Max(12, RootBorder.ActualWidth - 470);
        ToastPopup.VerticalOffset = 88;
        ToastPopup.IsOpen = true;
    }

    private void HideToast() => ToastPopup.IsOpen = false;

    private void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        if (_toastMode == ToastModeTranslation)
        {
            _ = SelectedTab?.View.CoreWebView2?.ExecuteScriptAsync("window.__lumenRestore()");
            HideToast();
            ShowToast("已恢复页面原文", "", "", "check-circle");
        }
        else if (_toastMode == ToastModePassword && _pendingCredentials is { } pending)
        {
            _passwords.AddOrUpdate(pending.Site, pending.User, pending.Pass);
            _pendingCredentials = null;
            HideToast();
            ShowToast("密码已加密保存", "", "", "key");
        }
        else
        {
            HideToast();
        }
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e)
    {
        if (_toastMode == ToastModePassword) _pendingCredentials = null;
        HideToast();
    }

    // =====================================================================
    // 右键鼠标手势 + 自绘右键菜单
    // =====================================================================

    private void HandleGesture(string code)
    {
        var tab = SelectedTab;
        var core = tab?.View.CoreWebView2;
        if (tab == null || core == null) return;

        switch (code)
        {
            case "U":  // 向上：回到顶部
                _ = core.ExecuteScriptAsync("window.scrollTo({top:0,behavior:'smooth'})");
                break;
            case "L":  // 向左：后退
                if (core.CanGoBack) core.GoBack();
                break;
            case "R":  // 向右：前进
                if (core.CanGoForward) core.GoForward();
                break;
            case "RD": // 右→下：刷新
            case "D":  // 向下：刷新
                core.Reload();
                break;
            case "DR": // 下→右：新标签页
                _ = CreateTabAsync(null);
                break;
            case "DL": // 下→左：关闭标签页
                CloseTab(tab);
                break;
            case "UR": // 上→右：下一个标签页
                CycleTab(1);
                break;
            case "UL": // 上→左：上一个标签页
                CycleTab(-1);
                break;
        }
    }

    private void StorePageContext(string json)
    {
        _pendingContext = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            _pendingContext = new PageContext(
                r.TryGetProperty("x", out var x) ? x.GetDouble() : 0,
                r.TryGetProperty("y", out var y) ? y.GetDouble() : 0,
                r.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "",
                r.TryGetProperty("link", out var l) ? l.GetString() ?? "" : "",
                r.TryGetProperty("editable", out var ed) && ed.GetBoolean());
        }
        catch
        {
            // 无效上下文直接忽略
        }
    }

    private void ShowPageContextMenu()
    {
        var ctx = _pendingContext;
        var tab = SelectedTab;
        var core = tab?.View.CoreWebView2;
        if (ctx == null || tab == null || core == null) return;

        var menu = new ContextMenu();

        if (!string.IsNullOrWhiteSpace(ctx.Link))
        {
            var link = ctx.Link;
            menu.Items.Add(Mi("在新标签页中打开链接", "external-link", "", () => _ = CreateTabAsync(link)));
            menu.Items.Add(Mi("复制链接地址", "copy", "", () =>
            {
                try { Clipboard.SetText(link); } catch { }
            }));
            menu.Items.Add(new Separator());
        }

        if (!string.IsNullOrWhiteSpace(ctx.Text))
        {
            var text = ctx.Text;
            menu.Items.Add(Mi("复制", "copy", "", () =>
            {
                try { Clipboard.SetText(text); } catch { }
            }));
        }

        if (ctx.Editable)
        {
            menu.Items.Add(Mi("粘贴", "copy", "", () =>
                _ = core.ExecuteScriptAsync("document.execCommand('paste')")));
        }

        menu.Items.Add(Mi("全选", "check", "Ctrl+A", () =>
            _ = core.ExecuteScriptAsync("window.getSelection().selectAllChildren(document.body)")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("后退", "arrow-left", "Alt+←", () => Back_Click(this, new RoutedEventArgs()), core.CanGoBack));
        menu.Items.Add(Mi("前进", "arrow-right", "Alt+→", () => Forward_Click(this, new RoutedEventArgs()), core.CanGoForward));
        menu.Items.Add(Mi("刷新", "refresh", "F5", () => core.Reload()));
        menu.Items.Add(Mi("翻译此页", "translate", "", () => _ = TranslateCurrentPageAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("在页面中查找", "search", "Ctrl+F", () => ShowFindBar()));
        menu.Items.Add(Mi("查看页面源代码", "code", "", () =>
            NavigateIn(tab, "view-source:" + tab.Url)));
        menu.Items.Add(Mi("检查元素", "code", "F12", () => core.OpenDevToolsWindow()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("右键手势说明", "mouse", "", ShowGestureHelp));

        // JS 坐标是 CSS 像素（= DIP），转成物理点后再换算回 WPF 的 DIP
        var screen = tab.View.PointToScreen(new Point(ctx.X, ctx.Y));
        var transform = (PresentationSource.FromVisual(tab.View) as HwndSource)
            ?.CompositionTarget?.TransformFromDevice;
        if (transform.HasValue) screen = transform.Value.Transform(screen);

        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Absolute;
        menu.PlacementTarget = null;
        menu.HorizontalOffset = screen.X;
        menu.VerticalOffset = screen.Y;
        menu.IsOpen = true;
    }

    private void ShowGestureHelp() => ShowToast(
        "按住右键拖动：↓ 或 →↓ 刷新  ↑回顶  ←后退  →前进  ↓→新标签  ↓←关标签  ↑→下个标签  ↑←上个标签",
        "", "", "\uE7A7");

    // =====================================================================
    // 网页翻译
    // =====================================================================

    private void Translate_Click(object sender, RoutedEventArgs e) => _ = TranslateCurrentPageAsync();

    private async Task TranslateCurrentPageAsync()
    {
        if (_translating) return;

        var tab = SelectedTab;
        var core = tab?.View.CoreWebView2;
        if (core == null) return;

        _translating = true;
        try
        {
            ShowToast("正在提取页面文本…", "", "", "search");

            // ExecuteScriptAsync 返回的是 JSON 编码的字符串，需要二次反序列化
            var encoded = await core.ExecuteScriptAsync("JSON.stringify(window.__lumenGetTexts())");
            var raw = JsonSerializer.Deserialize<string>(encoded) ?? "";
            var items = JsonSerializer.Deserialize<List<TextItem>>(raw) ?? new List<TextItem>();

            if (items.Count == 0)
            {
                ShowToast("这个页面没有可翻译的文本", "", "", "info");
                return;
            }

            var source = TranslationService.GuessSource(string.Join(" ", items.Select(i => i.Text)));
            var target = TranslationService.TargetFor(source);
            if (source == target)
            {
                ShowToast($"页面内容看起来已经是{TranslationService.LanguageName(target)}", "", "", "\uE946");
                return;
            }

            // 免费接口有配额，单次最多翻译约 4800 字符
            var selected = new List<TextItem>();
            var total = 0;
            foreach (var item in items)
            {
                if (total + item.Text.Length > 4800) break;
                selected.Add(item);
                total += item.Text.Length;
            }

            var chunks = TextChunker.Chunk(selected.Select(i => (i.Index, i.Text)).ToList());
            var pairs = new List<(int Index, string Text)>();

            for (var i = 0; i < chunks.Count; i++)
            {
                ShowToast($"正在翻译 {i + 1}/{chunks.Count}…", "", "", "search");

                string translated;
                try
                {
                    translated = await _translation.TranslateAsync(chunks[i].Payload, source, target);
                }
                catch
                {
                    continue; // 某一块失败就跳过，不影响其它文本
                }

                var lines = translated.Split('\n');
                if (lines.Length != chunks[i].Items.Count) continue;

                for (var j = 0; j < lines.Length; j++)
                {
                    var text = lines[j].Trim();
                    if (text.Length > 0 && text != chunks[i].Items[j].Text)
                    {
                        pairs.Add((chunks[i].Items[j].Index, text));
                    }
                }

                if (i < chunks.Count - 1) await Task.Delay(120);
            }

            if (pairs.Count == 0)
            {
                ShowToast("翻译失败：服务未返回有效结果", "", "", "alert-triangle");
                return;
            }

            // 生成形如 [[0,"你好"],[1,"世界"]] 的参数
            var args = "[" + string.Join(",", pairs.Select(p =>
                $"[{p.Index},{JsonSerializer.Serialize(p.Text)}]")) + "]";
            await core.ExecuteScriptAsync($"window.__lumenApply({args})");

            ShowToast(
                $"已翻译 {pairs.Count} 段 · {TranslationService.LanguageName(source)} → {TranslationService.LanguageName(target)}",
                "显示原文", ToastModeTranslation, "translate");
        }
        catch (Exception ex)
        {
            ShowToast("翻译失败：" + ex.Message, "", "", "alert-triangle");
        }
        finally
        {
            _translating = false;
        }
    }

    // =====================================================================
    // 密码储存与自动填充
    // =====================================================================

    private void Passwords_Click(object sender, RoutedEventArgs e)
    {
        var window = new PasswordManagerWindow(_passwords) { Owner = this };
        window.ShowDialog();
    }

    private void HandlePasswordMessage(string payload)
    {
        var parts = payload.Split('|');
        if (parts.Length < 2) return;

        if (parts[0] == "request")
        {
            var entry = _passwords.FindFor(parts[1]);
            if (entry == null) return;

            var password = _passwords.Decrypt(entry.Secret);
            if (string.IsNullOrEmpty(password)) return;

            var data = JsonSerializer.Serialize(new { u = entry.Username, p = password });
            _ = SelectedTab?.View.CoreWebView2?.ExecuteScriptAsync(
                $"window.dispatchEvent(new CustomEvent('__lumenFill',{{detail:{data}}}))");
        }
        else if (parts[0] == "save" && parts.Length >= 4)
        {
            var site = parts[1];
            var user = Uri.UnescapeDataString(parts[2]);
            var password = Uri.UnescapeDataString(parts[3]);
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(password)) return;

            // 没变化就不重复询问
            var existing = _passwords.FindFor(site);
            if (existing != null &&
                existing.Username.Equals(user, StringComparison.OrdinalIgnoreCase) &&
                _passwords.Decrypt(existing.Secret) == password)
            {
                return;
            }

            _pendingCredentials = (site, user, password);
            ShowToast($"保存 {PasswordStore.NormalizeSite(site)} 的密码？",
                "保存", ToastModePassword, "key");
        }
    }

    // =====================================================================
    // 窗口按钮
    // =====================================================================

    /// <summary>
    /// 标题栏拖动：标签栏是可交互客户区，原生 WindowChrome 命中测试不生效，
    /// 这里在空白区域显式接管拖动；双击切换最大化。
    /// </summary>
    private void TitleBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<Button>(source) != null ||
            FindAncestor<ListBoxItem>(source) != null ||
            FindAncestor<TextBox>(source) != null)
        {
            return; // 控件自身要响应点击，不抢拖动
        }

        if (e.ClickCount == 2)
        {
            Maximize_Click(sender, e);
            e.Handled = true;
            return;
        }

        // 最大化状态下先还原，把窗口放回鼠标位置再拖
        if (WindowState == WindowState.Maximized)
        {
            var screen = PointToScreen(e.GetPosition(this));
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            WindowState = WindowState.Normal;

            var x = screen.X / dpi - ActualWidth / 2;
            var y = screen.Y / dpi - 20;
            var work = SystemParameters.WorkArea;
            Left = Math.Max(work.Left, Math.Min(x, work.Right - ActualWidth));
            Top = Math.Max(work.Top, Math.Min(y, work.Bottom - 60));
        }

        try
        {
            DragMove();
        }
        catch
        {
            // 鼠标释放过快等情况忽略
        }
        e.Handled = true;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>真正退出应用（托盘菜单 / 主菜单"退出"）。</summary>
    private void ExitApp()
    {
        _reallyExit = true;
        _trayIcon?.Dispose();
        _trayIcon = null;
        Close();
        Application.Current.Shutdown();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        SyncMaxIcon();
        RootBorder.BorderThickness = new Thickness(maximized ? 0 : 1);

        if (maximized)
        {
            // WindowChrome 最大化会把窗口撑出工作区一圈，这里直接钉回工作区
            Dispatcher.InvokeAsync(SnapToWorkArea, DispatcherPriority.Loaded);
        }

        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "还原" : "最大化";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x001A;
        const int WM_GETMINMAXINFO = 0x0024;

        if (msg == WM_SETTINGCHANGE)
        {
            App.Theme.Apply(ThemeManager.IsSystemDark());
        }
        else if (msg == WM_GETMINMAXINFO)
        {
            // 必须标记已处理，否则 WindowChrome 自己的处理会覆盖回去
            if (ClampMaximizedBounds(hwnd, lParam)) handled = true;
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 无边框窗口 + WindowChrome 最大化时会比工作区大出一圈边框，
    /// 这里直接把最大化尺寸钳到显示器工作区，避免内容被裁掉。
    /// </summary>
    private static bool ClampMaximizedBounds(IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return false;

        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var work = info.rcWork;
        var screen = info.rcMonitor;

        mmi.ptMaxPosition.X = work.Left - screen.Left;
        mmi.ptMaxPosition.Y = work.Top - screen.Top;
        mmi.ptMaxSize.X = work.Right - work.Left;
        mmi.ptMaxSize.Y = work.Bottom - work.Top;

        Marshal.StructureToPtr(mmi, lParam, true);
        return true;
    }

    private void SnapToWorkArea()
    {
        if (WindowState != WindowState.Maximized) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return;

        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        var work = info.rcWork;
        SetWindowPos(hwnd, IntPtr.Zero,
            work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top,
            SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    private const int SwpNoZOrder = 0x0004;
    private const int SwpNoActivate = 0x0010;
    private const int SwpFrameChanged = 0x0020;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, int uFlags);

    private const int MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint ptReserved;
        public NativePoint ptMaxSize;
        public NativePoint ptMaxPosition;
        public NativePoint ptMinTrackSize;
        public NativePoint ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public int dwFlags;
    }

    private void OnThemeChanged(bool dark)
    {
        foreach (var tab in _tabs)
        {
            tab.View.DefaultBackgroundColor = ToDrawingColor(App.Theme.ContentBackground);
            if (tab.View.CoreWebView2 != null)
            {
                tab.View.CoreWebView2.Profile.PreferredColorScheme = dark
                    ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Light;
            }
        }
        UpdateChromeState();
    }

    // =====================================================================
    // 加载进度
    // =====================================================================

    private void StartProgress()
    {
        _progressTimer?.Stop();
        ProgressFill.Opacity = 1;
        ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0, 0.32, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });

        _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _progressTimer.Tick += (_, _) =>
        {
            var current = ProgressScale.ScaleX;
            if (current >= 0.9)
            {
                _progressTimer?.Stop();
                return;
            }
            ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(current, current + 0.05, TimeSpan.FromMilliseconds(240)));
        };
        _progressTimer.Start();
    }

    private void FinishProgress()
    {
        _progressTimer?.Stop();
        _progressTimer = null;

        var toFull = new DoubleAnimation(ProgressScale.ScaleX, 1, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        toFull.Completed += (_, _) =>
        {
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(240))
            {
                BeginTime = TimeSpan.FromMilliseconds(140),
            };
            ProgressFill.BeginAnimation(OpacityProperty, fade);
        };
        ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, toFull);
    }

    // =====================================================================
    // 下载
    // =====================================================================

    private void OnDownloadStarting(BrowserTab tab, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true; // 接管界面（WPF 下没有内置下载 UI）

        var op = e.DownloadOperation;
        var fileName = Path.GetFileName(e.ResultFilePath);
        _downloadPath = e.ResultFilePath;

        if (tab.IsNewTabPage == false && !string.IsNullOrWhiteSpace(tab.Title))
        {
            DownloadName.Text = fileName;
        }
        else
        {
            DownloadName.Text = fileName;
        }
        DownloadName.ToolTip = e.ResultFilePath;
        DownloadProgress.Value = 0;
        DownloadState.Text = "0%";
        DownloadBar.Visibility = Visibility.Visible;

        void Refresh()
        {
            var total = op.TotalBytesToReceive ?? 0;
            var received = op.BytesReceived;
            if (total > 0)
            {
                var pct = Math.Round(received * 100.0 / total, 1);
                DownloadProgress.Value = pct;
                DownloadState.Text = pct.ToString("0.#") + "%";
            }
            else
            {
                DownloadState.Text = FormatSize(received);
            }

            if (op.State == CoreWebView2DownloadState.Completed)
            {
                DownloadProgress.Value = 100;
                DownloadState.Text = "已完成";
            }
            else if (op.State == CoreWebView2DownloadState.Interrupted)
            {
                DownloadState.Text = "已中断";
            }
        }

        op.BytesReceivedChanged += (_, _) => Refresh();
        op.StateChanged += (_, _) => Refresh();

        DownloadName.MouseLeftButtonUp -= OpenDownloadLocation;
        DownloadName.MouseLeftButtonUp += OpenDownloadLocation;
    }

    private void OpenDownloadLocation(object sender, MouseButtonEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_downloadPath) || !File.Exists(_downloadPath)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_downloadPath}\"")
            {
                UseShellExecute = true,
            });
        }
        catch { }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => bytes + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#") + " KB",
        _ => (bytes / 1024.0 / 1024).ToString("0.#") + " MB",
    };

    private void DownloadClose_Click(object sender, RoutedEventArgs e)
    {
        DownloadBar.Visibility = Visibility.Collapsed;
    }

    private void Downloads_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "暂无下载任务", IsEnabled = false });
        var open = Mi("打开下载文件夹", "folder", "", () =>
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            try { Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); } catch { }
        });
        open.Click += (_, _) =>
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            try { Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); } catch { }
        };
        menu.Items.Add(open);

        menu.PlacementTarget = DownloadsButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // =====================================================================
    // 菜单
    // =====================================================================

    private static MenuItem Mi(string header, string iconKey, string gesture, Action action, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = header,
            InputGestureText = gesture,
            IsEnabled = enabled,
        };
        if (Icon(iconKey) is { } g)
        {
            item.Icon = new LmIcon { Data = g, FillData = Icon(iconKey + ".Fill"), Width = 16, Height = 16 };
        }
        item.Click += (_, _) => action();
        return item;
    }

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();

        menu.Items.Add(Mi("新建标签页", "plus", "Ctrl+T", () => _ = CreateTabAsync(null)));
        menu.Items.Add(Mi("重新打开关闭的标签页", "tab", "Ctrl+Shift+T", ReopenClosedTab, _closedTabs.Count > 0));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("历史记录", "history", "Ctrl+H", () => _ = ShowHistoryAsync()));
        menu.Items.Add(Mi("下载", "download", "Ctrl+J", () => DownloadBar.Visibility = Visibility.Visible));
        menu.Items.Add(Mi(BookmarkBar.Visibility == Visibility.Visible ? "隐藏书签栏" : "显示书签栏",
            "bookmark", "Ctrl+Shift+B", () => ToggleBookmarkBar()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("放大", "zoom-in", "Ctrl++", () => Zoom(0.1, true)));
        menu.Items.Add(Mi("缩小", "zoom-out", "Ctrl+-", () => Zoom(-0.1, true)));
        menu.Items.Add(Mi("重置缩放", "refresh", "Ctrl+0", () => Zoom(0, false, reset: true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("在页面中查找", "search", "Ctrl+F", () => ShowFindBar()));
        menu.Items.Add(Mi("翻译此页", "translate", "", () => _ = TranslateCurrentPageAsync()));
        menu.Items.Add(Mi("密码管理", "key", "", () =>
        {
            var window = new PasswordManagerWindow(_passwords) { Owner = this };
            window.ShowDialog();
        }));
        menu.Items.Add(Mi("右键手势说明", "mouse", "", ShowGestureHelp));
        menu.Items.Add(Mi("打印", "print", "Ctrl+P", () =>
        {
            SelectedTab?.View.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
        }));
        menu.Items.Add(Mi("开发者工具", "code", "F12", () => SelectedTab?.View.CoreWebView2?.OpenDevToolsWindow()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Mi("关于 Lumen", "info", "", () => MessageBox.Show(this,
            "Lumen 1.0\n\n一个基于 .NET 与 WebView2 的轻量浏览器。\n" +
            "内核：Edge WebView2 (Chromium)\n" +
            "配置目录：" + Path.GetDirectoryName(UserDataDir),
            "关于 Lumen", MessageBoxButton.OK, MessageBoxImage.Information)));
        menu.Items.Add(Mi("退出", "x", "Alt+F4", ExitApp));

        menu.PlacementTarget = MenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async Task ShowHistoryAsync()
    {
        var core = SelectedTab?.View.CoreWebView2;
        if (core == null) return;

        var menu = new ContextMenu();
        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            using var doc = JsonDocument.Parse(json);
            var entries = doc.RootElement.GetProperty("entries").EnumerateArray().ToList();
            var current = doc.RootElement.GetProperty("currentIndex").GetInt32();

            foreach (var (entry, i) in entries.Select((x, i) => (x, i)).Reverse().Take(15))
            {
                var title = entry.GetProperty("title").GetString();
                var url = entry.GetProperty("url").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(title)) title = url;
                var header = $"{(i == current ? "● " : "   ")}{Truncate(title!, 46)}";
                menu.Items.Add(Mi(header, "globe", "", () => NavigateIn(SelectedTab, url)));
            }

            if (entries.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "暂无历史记录", IsEnabled = false });
            }
        }
        catch
        {
            menu.Items.Add(new MenuItem { Header = "无法读取历史记录", IsEnabled = false });
        }

        menu.PlacementTarget = MenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>按资源键取图标几何，找不到返回 null（界面上就是无图标）。</summary>
    private static Geometry? Icon(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (!key.StartsWith("Lm.Icon.", StringComparison.Ordinal))
        {
            // kebab-case -> PascalCase（资源键是 PascalCase；WPF 资源键查找区分大小写）
            var sb = new System.Text.StringBuilder("Lm.Icon.");
            foreach (var part in key.Split('-'))
            {
                if (part.Length == 0) continue;
                sb.Append(char.ToUpperInvariant(part[0]));
                if (part.Length > 1) sb.Append(part, 1, part.Length - 1);
            }
            key = sb.ToString();
        }
        return Application.Current.TryFindResource(key) as Geometry;
    }

    private void SyncMaxIcon()
    {
        var restore = WindowState == WindowState.Maximized;
        MaxIcon.Data = Icon(restore ? "restore" : "maximize");
        MaxButton.ToolTip = restore ? "还原" : "最大化";
    }

    private void SetSecurityIcon(string key, string brushKey)
    {
        SecurityIcon.Data = Icon(key);
        SecurityIcon.FillData = Icon(key + ".Fill");
        SecurityIcon.Foreground = (Brush)FindResource(brushKey);
    }

    private static System.Drawing.Color ToDrawingColor(Color c) =>
        System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    private void Zoom(double delta, bool relative, bool reset = false)
    {
        var core = SelectedTab?.View.CoreWebView2;
        if (core == null) return;

        var view = SelectedTab?.View;
        if (view == null) return;

        if (reset) view.ZoomFactor = 1.0;
        else if (relative) view.ZoomFactor = Math.Clamp(view.ZoomFactor + delta, 0.25, 5.0);
        else view.ZoomFactor = delta;
    }

    // =====================================================================
    // 查找
    // =====================================================================

    private void ShowFindBar()
    {
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void HideFindBar()
    {
        FindBar.Visibility = Visibility.Collapsed;
        SelectedTab?.View.Focus();
    }

    private void FindClose_Click(object sender, RoutedEventArgs e) => HideFindBar();

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                DoFind(FindBox.Text, backwards: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                e.Handled = true;
                break;
            case Key.Escape:
                HideFindBar();
                e.Handled = true;
                break;
        }
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (FindBar.Visibility == Visibility.Visible) DoFind(FindBox.Text, backwards: false);
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => DoFind(FindBox.Text, backwards: false);

    private void FindPrev_Click(object sender, RoutedEventArgs e) => DoFind(FindBox.Text, backwards: true);

    private async void DoFind(string text, bool backwards)
    {
        var core = SelectedTab?.View.CoreWebView2;
        if (core == null) return;

        if (string.IsNullOrEmpty(text))
        {
            FindStatus.Text = "";
            return;
        }

        try
        {
            var arg = JsonSerializer.Serialize(text);
            var script = $"window.find({arg}, false, {(backwards ? "true" : "false")}, true, false, true, false)";
            var result = await core.ExecuteScriptAsync(script);
            FindStatus.Text = result == "true" ? "" : "无结果";
        }
        catch
        {
            FindStatus.Text = "";
        }
    }

    // =====================================================================
    // 全屏
    // =====================================================================

    private void SetFullScreen(bool on)
    {
        if (on == _isFullScreen) return;
        _isFullScreen = on;

        if (on)
        {
            WindowState = WindowState.Maximized;
            TitleBarRow.Height = new GridLength(0);
            ToolbarRow.Height = new GridLength(0);
            RootBorder.BorderThickness = new Thickness(0);
        }
        else
        {
            TitleBarRow.Height = new GridLength(40);
            ToolbarRow.Height = new GridLength(44);
            RootBorder.BorderThickness = new Thickness(1);
        }
    }

    // =====================================================================
    // 快捷键
    // =====================================================================

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.T:
                    if (shift) ReopenClosedTab(); else _ = CreateTabAsync(null);
                    e.Handled = true;
                    return;
                case Key.W:
                    CloseTab();
                    e.Handled = true;
                    return;
                case Key.L:
                    AddressBox.Focus();
                    AddressBox.SelectAll();
                    e.Handled = true;
                    return;
                case Key.R:
                    SelectedTab?.View.CoreWebView2?.Reload();
                    e.Handled = true;
                    return;
                case Key.D:
                    Star_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                case Key.F:
                    ShowFindBar();
                    e.Handled = true;
                    return;
                case Key.H:
                    _ = ShowHistoryAsync();
                    e.Handled = true;
                    return;
                case Key.B when shift:
                    ToggleBookmarkBar();
                    e.Handled = true;
                    return;
                case Key.Tab:
                    CycleTab(shift ? -1 : 1);
                    e.Handled = true;
                    return;
                case Key.OemPlus:
                case Key.Add:
                    Zoom(0.1, true);
                    e.Handled = true;
                    return;
                case Key.OemMinus:
                case Key.Subtract:
                    Zoom(-0.1, true);
                    e.Handled = true;
                    return;
                case Key.D0:
                    Zoom(0, false, reset: true);
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.F5)
        {
            SelectedTab?.View.CoreWebView2?.Reload();
            e.Handled = true;
        }
        else if (e.Key == Key.F12)
        {
            SelectedTab?.View.CoreWebView2?.OpenDevToolsWindow();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _isFullScreen)
        {
            SetFullScreen(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            Back_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            Forward_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    /// <summary>处理来自网页脚本的快捷键（WebView2 子窗口里的按键不会冒泡到 WPF）。</summary>
    private void HandleShortcut(string action)
    {
        switch (action)
        {
            case "newtab": _ = CreateTabAsync(null); break;
            case "closetab": CloseTab(); break;
            case "reopentab": ReopenClosedTab(); break;
            case "nexttab": CycleTab(1); break;
            case "focusaddr":
                Activate();
                AddressBox.Focus();
                AddressBox.SelectAll();
                break;
            case "bookmark": Star_Click(this, new RoutedEventArgs()); break;
            case "find": ShowFindBar(); break;
            case "reload":
                SelectedTab?.View.CoreWebView2?.Reload();
                break;
            case "history": _ = ShowHistoryAsync(); break;
            case "togglebookmarks": ToggleBookmarkBar(); break;
            case "zoomin": Zoom(0.1, true); break;
            case "zoomout": Zoom(-0.1, true); break;
            case "zoomreset": Zoom(0, false, reset: true); break;
            case "devtools": SelectedTab?.View.CoreWebView2?.OpenDevToolsWindow(); break;
            case "escape":
                if (_isFullScreen) SetFullScreen(false);
                break;
        }
    }

    private void CycleTab(int direction)
    {
        if (_tabs.Count < 2) return;
        var index = TabStrip.SelectedIndex;
        index = (index + direction + _tabs.Count) % _tabs.Count;
        TabStrip.SelectedIndex = index;
    }

    // =====================================================================
    // 新标签页
    // =====================================================================

    private void NavigateNewTabPage(BrowserTab tab)
    {
        _newTabHtml ??= LoadResource("LumenBrowser.Assets.NewTab.html");
        tab.IsNewTabPage = true;
        tab.Title = "新标签页";
        tab.Favicon = null;
        tab.View.CoreWebView2?.NavigateToString(_newTabHtml ?? "<h1>New Tab</h1>");
    }

    private static string? LoadResource(string name)
    {
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(name);
            if (stream == null) return null;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    // =====================================================================
    // 关闭
    // =====================================================================

    /// <summary>点关闭按钮默认收到系统托盘，真正退出走托盘菜单或主菜单的"退出"。</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_reallyExit)
        {
            e.Cancel = true;
            Hide();
            EnsureTrayIcon();
            return;
        }

        foreach (var tab in _tabs.ToList())
        {
            try { tab.View.Dispose(); } catch { }
        }
        base.OnClosed(e);
    }

    private void EnsureTrayIcon()
    {
        if (_trayIcon != null) return;

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("打开 Lumen", null, (_, _) => RestoreFromTray());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(ExitApp));

        _trayIcon = new WinForms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "Lumen 浏览器",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        _trayIcon.ShowBalloonTip(2000, "Lumen", "Lumen 已收到系统托盘，双击图标即可恢复窗口。", WinForms.ToolTipIcon.Info);
    }

    private static SD.Icon LoadAppIcon()
    {
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("LumenBrowser.Assets.lumen.ico");
            if (stream != null) return new SD.Icon(stream);
        }
        catch { }
        try { return SD.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SD.SystemIcons.Application; }
        catch { return SD.SystemIcons.Application; }
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    // =====================================================================
    // 工具方法
    // =====================================================================

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T match) return match;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject? node) where T : DependencyObject
    {
        if (node == null) return null;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T match) return match;
            var deeper = FindDescendant<T>(child);
            if (deeper != null) return deeper;
        }
        return null;
    }

    /// <summary>注入到每个页面的键盘桥接脚本。</summary>
    private const string KeyboardBridgeScript = """
        (function () {
          if (window.__lumenBridge) return;
          window.__lumenBridge = true;
          var post = function (m) {
            try { window.chrome.webview.postMessage('key|' + m); } catch (e) {}
          };
          window.addEventListener('keydown', function (e) {
            var k = (e.key || '').toLowerCase();
            var ctrl = e.ctrlKey || e.metaKey;
            if (ctrl && !e.shiftKey && !e.altKey) {
              var map = { t: 'newtab', w: 'closetab', l: 'focusaddr', d: 'bookmark',
                          f: 'find', r: 'reload', h: 'history' };
              if (map[k]) { e.preventDefault(); post(map[k]); return; }
              if (k === 'tab') { e.preventDefault(); post('nexttab'); return; }
              if (k === '+' || k === '=') { e.preventDefault(); post('zoomin'); return; }
              if (k === '-') { e.preventDefault(); post('zoomout'); return; }
              if (k === '0') { e.preventDefault(); post('zoomreset'); return; }
            } else if (ctrl && e.shiftKey && !e.altKey) {
              if (k === 't') { e.preventDefault(); post('reopentab'); return; }
              if (k === 'b') { e.preventDefault(); post('togglebookmarks'); return; }
            } else if (!ctrl && !e.altKey) {
              if (e.key === 'F5') { e.preventDefault(); post('reload'); return; }
              if (e.key === 'F12') { e.preventDefault(); post('devtools'); return; }
            }
          }, true);
        })();
        """;
}
