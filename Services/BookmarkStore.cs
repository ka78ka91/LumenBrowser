using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace LumenBrowser;

public sealed class Bookmark
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>书签持久化：%AppData%\Lumen\bookmarks.json</summary>
public sealed class BookmarkStore
{
    private readonly string _path;
    private readonly ObservableCollection<Bookmark> _items = new();

    public ObservableCollection<Bookmark> Items => _items;

    public BookmarkStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lumen");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "bookmarks.json");
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var json = File.ReadAllText(_path);
            var list = JsonSerializer.Deserialize<List<Bookmark>>(json);
            if (list != null)
            {
                foreach (var item in list.Where(x => !string.IsNullOrWhiteSpace(x.Url)))
                {
                    _items.Add(item);
                }
            }
        }
        catch
        {
            // 损坏的配置直接忽略，下次保存会覆盖
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(_items,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 忽略写入失败
        }
    }

    public bool Contains(string url) =>
        _items.Any(b => string.Equals(b.Url, url, StringComparison.OrdinalIgnoreCase));

    public void Add(string name, string url)
    {
        if (Contains(url)) return;
        _items.Add(new Bookmark { Name = string.IsNullOrWhiteSpace(name) ? url : name, Url = url });
        Save();
    }

    public void Remove(string url)
    {
        for (var i = _items.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_items[i].Url, url, StringComparison.OrdinalIgnoreCase))
            {
                _items.RemoveAt(i);
            }
        }
        Save();
    }
}
