using System.Net.Http;
using System.Text.Json;

namespace LumenBrowser;

/// <summary>
/// 免费的 MyMemory 翻译接口（单次 500 字符，无需密钥）。
/// 只用于把页面可见文本分段翻译，失败时保持原文。
/// </summary>
public sealed class TranslationService
{
    private const string Endpoint = "https://api.mymemory.translated.net/get";

    private readonly HttpClient _client = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
    };

    public async Task<string> TranslateAsync(string text, string from, string to,
        CancellationToken cancellationToken = default)
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["q"] = text,
            ["langpair"] = $"{from}|{to}",
        });

        using var response = await _client.PostAsync(Endpoint, form, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = doc.RootElement;

        if (!root.TryGetProperty("responseStatus", out var status) || status.GetInt32() != 200)
        {
            var detail = root.TryGetProperty("responseDetails", out var d) ? d.GetString() : "翻译服务不可用";
            throw new InvalidOperationException(detail ?? "翻译服务不可用");
        }

        return root.GetProperty("responseData").GetProperty("translatedText").GetString() ?? text;
    }

    /// <summary>根据汉字占比粗判源语言，够用且不额外发网络请求。</summary>
    public static string GuessSource(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "en";

        var cjk = text.Count(c => c is >= '\u4e00' and <= '\u9fff');
        var letters = text.Count(char.IsLetter);
        if (letters == 0) return "en";

        return (double)cjk / letters > 0.25 ? "zh-CN" : "en";
    }

    public static string TargetFor(string source) => source == "zh-CN" ? "en" : "zh-CN";

    public static string LanguageName(string code) => code switch
    {
        "zh-CN" => "简体中文",
        "en" => "英语",
        "ja" => "日语",
        "ko" => "韩语",
        "fr" => "法语",
        "de" => "德语",
        "es" => "西班牙语",
        "ru" => "俄语",
        _ => code,
    };
}

/// <summary>把一个文本节点集合切成不超过 450 字符的请求块。</summary>
public sealed record TextChunk(int StartIndex, List<(int Index, string Text)> Items, string Payload);

public static class TextChunker
{
    public const int MaxChars = 450;

    public static List<TextChunk> Chunk(List<(int Index, string Text)> nodes)
    {
        var result = new List<TextChunk>();
        var current = new List<(int, string)>();
        var length = 0;

        foreach (var node in nodes)
        {
            var text = node.Text.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (text.Length == 0) continue;

            // 单段超长直接跳过，避免破坏对照关系
            if (text.Length > MaxChars) continue;

            if (current.Count > 0 && length + 1 + text.Length > MaxChars)
            {
                result.Add(Make(current));
                current = new List<(int, string)>();
                length = 0;
            }

            current.Add((node.Index, text));
            length += current.Count > 1 ? 1 + text.Length : text.Length;
        }

        if (current.Count > 0) result.Add(Make(current));
        return result;
    }

    private static TextChunk Make(List<(int, string)> items) =>
        new(items[0].Item1, items, string.Join("\n", items.Select(i => i.Item2)));
}
