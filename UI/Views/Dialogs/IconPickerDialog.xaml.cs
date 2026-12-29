using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RCMenuManager.Infrastructure.Shell;

namespace RCMenuManager.UI.Views.Dialogs;

public partial class IconPickerDialog : Window
{
    private readonly IconExtractor _icons;
    private CancellationTokenSource? _cts;

    public sealed record IconEntry(string Expression, string IndexLabel, ImageSource Image);
    public ObservableCollection<IconEntry> Entries { get; } = new();
    public string SelectedExpression { get; private set; } = string.Empty;

    public IconPickerDialog(IconExtractor icons, string? initialExpression = null)
    {
        _icons = icons;
        InitializeComponent();
        IconList.ItemsSource = Entries;
        if (!string.IsNullOrWhiteSpace(initialExpression))
        {
            var (path, _) = IconExtractor.ParseIconExpression(initialExpression);
            PathBox.Text = path;
        }
        Loaded += (_, _) => LoadIconsAsync();
        Closed += (_, _) => { _cts?.Cancel(); _cts?.Dispose(); };
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择包含图标的文件",
            Filter = "可执行文件/DLL/图标 (*.exe;*.dll;*.ico)|*.exe;*.dll;*.ico|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true)
        {
            PathBox.Text = dlg.FileName;
            LoadIconsAsync();
        }
    }

    private void OnLoadClick(object sender, RoutedEventArgs e) => LoadIconsAsync();

    private async void LoadIconsAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var file = PathBox.Text.Trim();
        Entries.Clear();
        StatusText.Text = "正在异步枚举图标…";
        StatusText.Visibility = Visibility.Visible;

        try
        {
            var list = await _icons.EnumerateIconsAsync(file, 120, token);
            if (token.IsCancellationRequested) return;
            for (var i = 0; i < list.Count; i++)
                Entries.Add(new IconEntry(list[i].Expression, $"#{i}", list[i].Image));
            StatusText.Visibility = Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Entries.Count == 0) StatusText.Text = "未找到可用图标资源";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载失败：{ex.Message}";
        }
    }

    private void OnItemDoubleClick(object sender, MouseButtonEventArgs e) => AcceptSelection();
    private void OnOkClick(object sender, RoutedEventArgs e) => AcceptSelection();
    private void OnCancelClick(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }

    private void AcceptSelection()
    {
        if (IconList.SelectedItem is IconEntry entry)
            SelectedExpression = entry.Expression;
        else
            SelectedExpression = PathBox.Text.Trim();
        DialogResult = true;
        Close();
    }
}
