using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace LumenBrowser;

public partial class App : Application
{
    public static ThemeManager Theme { get; private set; } = null!;

    /// <summary>命令行传入的起始地址：Lumen.exe https://example.com</summary>
    public static string? StartupUrl { get; private set; }

    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "crash.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        Perf.Reset(); Perf.Mark("App.OnStartup");
        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            MessageBox.Show(args.Exception.Message, "Lumen 遇到问题",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log(args.ExceptionObject as Exception);

        StartupUrl = e.Args.FirstOrDefault(a => !a.StartsWith('-'));

        Theme = new ThemeManager();
        Theme.Apply(ResolveTheme(), force: true);
        base.OnStartup(e);
    }

    /// <summary>默认跟随系统，可用 LUMEN_THEME=dark/light 强制覆盖。</summary>
    public static bool ResolveTheme() =>
        Environment.GetEnvironmentVariable("LUMEN_THEME") switch
        {
            "dark" => true,
            "light" => false,
            _ => ThemeManager.IsSystemDark(),
        };

    private static void Log(Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:u}]\n{ex}\n\n");
        }
        catch
        {
            // 日志写不进去就算了
        }
    }
}
