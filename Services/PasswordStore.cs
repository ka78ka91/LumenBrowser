using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LumenBrowser;

public sealed class PasswordEntry
{
    public string Site { get; set; } = "";
    public string Username { get; set; } = "";
    public string Secret { get; set; } = "";   // DPAPI 加密后的密文

    public string DisplaySite => string.IsNullOrEmpty(Site) ? "(未知站点)" : Site;

    public string MaskedPassword => string.IsNullOrEmpty(Secret) ? "" : "••••••••";
}

/// <summary>
/// 轻量密码保险箱：明文只在内存里，落盘用 Windows DPAPI 按当前用户加密。
/// 存放位置：%LocalAppData%\Lumen\passwords.json
/// </summary>
public sealed class PasswordStore
{
    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("LumenBrowser.Vault.v1");

    private readonly string _path;
    private readonly List<PasswordEntry> _items = new();

    public IReadOnlyList<PasswordEntry> Items => _items;

    public PasswordStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "passwords.json");
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<PasswordEntry>>(File.ReadAllText(_path));
            if (list != null) _items.AddRange(list.Where(e => !string.IsNullOrWhiteSpace(e.Site)));
        }
        catch
        {
            // 解密失败/文件损坏：忽略，不把原文暴露出去
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(_items,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 忽略落盘失败
        }
    }

    public string Encrypt(string plain) => Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    public string Decrypt(string secret)
    {
        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(secret), Entropy, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return "";
        }
    }

    public void AddOrUpdate(string site, string username, string password)
    {
        site = NormalizeSite(site);
        if (string.IsNullOrWhiteSpace(site) || string.IsNullOrWhiteSpace(username)) return;

        var existing = _items.FirstOrDefault(e =>
            e.Site.Equals(site, StringComparison.OrdinalIgnoreCase) &&
            e.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

        var encrypted = Encrypt(password);
        if (existing != null)
        {
            existing.Secret = encrypted;
        }
        else
        {
            _items.Add(new PasswordEntry
            {
                Site = site,
                Username = username,
                Secret = encrypted,
            });
        }
        Save();
    }

    public void Remove(PasswordEntry entry)
    {
        _items.Remove(entry);
        Save();
    }

    public PasswordEntry? FindFor(string url)
    {
        var host = NormalizeSite(url);
        if (string.IsNullOrEmpty(host)) return null;

        // 精确匹配优先，其次去掉 www.，最后匹配同域（含子域）
        var exact = _items.FirstOrDefault(e =>
            e.Site.Equals(host, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;

        var bare = StripWww(host);
        var byBare = _items.FirstOrDefault(e =>
            StripWww(e.Site).Equals(bare, StringComparison.OrdinalIgnoreCase));
        if (byBare != null) return byBare;

        return _items.FirstOrDefault(e =>
        {
            var s = StripWww(e.Site);
            return s.EndsWith("." + bare, StringComparison.OrdinalIgnoreCase) ||
                   bare.EndsWith("." + s, StringComparison.OrdinalIgnoreCase);
        });
    }

    public static string NormalizeSite(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var s = value.Trim();
        if (s.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(s, UriKind.Absolute, out var uri))
        {
            return uri.Host;
        }
        var cut = s.IndexOfAny(new[] { '/', '?', '#' });
        if (cut > 0) s = s[..cut];
        return s.Split(':')[0].Trim();
    }

    private static string StripWww(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
}
