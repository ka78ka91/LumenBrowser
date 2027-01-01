using System.Diagnostics;
using System.IO;

namespace LumenBrowser;

/// <summary>启动/导航计时：设置环境变量 LUMEN_PERF=1 时写入 %LocalAppData%\Lumen\perf.log。</summary>
public static class Perf
{
    private static readonly Stopwatch Watch = Stopwatch.StartNew();
    private static readonly bool Enabled =
        Environment.GetEnvironmentVariable("LUMEN_PERF") == "1";
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "perf.log");

    public static void Mark(string label)
    {
        if (!Enabled) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{Watch.ElapsedMilliseconds,5} ms  {label}\n");
        }
        catch
        {
            // 计时失败不影响使用
        }
    }

    public static void Reset()
    {
        if (!Enabled) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.WriteAllText(LogPath, "");
        }
        catch { }
    }
}
