using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LumenBrowser;

public partial class PasswordManagerWindow : Window
{
    private readonly PasswordStore _store;
    private readonly HashSet<PasswordEntry> _revealed = new();

    public PasswordManagerWindow(PasswordStore store)
    {
        InitializeComponent();
        _store = store;
        EntryList.ItemsSource = _store.Items;

        SiteBox.Focus();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var site = SiteBox.Text.Trim();
        var user = UserBox.Text.Trim();
        var pass = PassBox.Password;

        if (string.IsNullOrWhiteSpace(site) || string.IsNullOrWhiteSpace(user) || pass.Length == 0)
        {
            MessageBox.Show(this, "请填写网站、用户名和密码。", "Lumen",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _store.AddOrUpdate(site, user, pass);
        PassBox.Clear();
        Refresh();
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PasswordEntry entry } button) return;

        if (_revealed.Contains(entry))
        {
            _revealed.Remove(entry);
            button.Content = "显示";
            SetSecretText(button, entry.MaskedPassword);
        }
        else
        {
            _revealed.Add(entry);
            button.Content = "隐藏";
            SetSecretText(button, _store.Decrypt(entry.Secret));
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PasswordEntry entry })
        {
            _revealed.Remove(entry);
            _store.Remove(entry);
            Refresh();
        }
    }

    private void SetSecretText(DependencyObject node, string text)
    {
        var target = FindNamedDescendant<TextBlock>(node, "SecretText");
        if (target != null) target.Text = text;
    }

    private static T? FindNamedDescendant<T>(DependencyObject node, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T typed && typed.Name == name) return typed;

            var deeper = FindNamedDescendant<T>(child, name);
            if (deeper != null) return deeper;
        }
        return null;
    }

    private void Refresh()
    {
        EntryList.ItemsSource = null;
        EntryList.ItemsSource = _store.Items;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
