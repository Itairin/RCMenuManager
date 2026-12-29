using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.UI.ViewModels;

namespace RCMenuManager.UI.Views.Dialogs;

public partial class AddEntryDialog : Window
{
    private readonly IconExtractor _icons;
    private readonly AddEntryMode _mode;

    public RegistryHive TargetHive => HiveHklm.IsChecked == true ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;

    public AddEntryDialog(IconExtractor icons, AddEntryMode mode, string heading)
    {
        _icons = icons;
        _mode = mode;
        InitializeComponent();
        Title = heading;
        HeadingBlock.Text = heading;

        switch (mode)
        {
            case AddEntryMode.RootVerb:
                VerbPanel.Visibility = Visibility.Visible;
                HivePanel.Visibility = Visibility.Visible;
                break;
            case AddEntryMode.ChildVerb:
                VerbPanel.Visibility = Visibility.Visible;
                HivePanel.Visibility = Visibility.Collapsed;
                VerbParentOnlyBox.Visibility = Visibility.Collapsed;
                break;
            case AddEntryMode.ShellNew:
                ShellNewPanel.Visibility = Visibility.Visible;
                break;
            case AddEntryMode.SendTo:
                SendToPanel.Visibility = Visibility.Visible;
                break;
        }
    }

    public VerbDraft BuildVerbDraft() => new()
    {
        VerbName = VerbNameBox.Text.Trim(),
        DisplayName = string.IsNullOrWhiteSpace(VerbDisplayBox.Text) ? VerbNameBox.Text.Trim() : VerbDisplayBox.Text.Trim(),
        OriginalDisplayName = VerbDisplayBox.Text.Trim(),
        Command = VerbCommandBox.Text.Trim(),
        IconExpression = string.IsNullOrWhiteSpace(VerbIconBox.Text) ? null : VerbIconBox.Text.Trim(),
        Position = PosTop.IsChecked == true ? "Top" : PosBottom.IsChecked == true ? "Bottom" : "Default",
        IsExtended = VerbExtendedBox.IsChecked == true,
        IsParentOnly = VerbParentOnlyBox.IsChecked == true,
    };

    public ShellNewDraft BuildShellNewDraft()
    {
        var mode = (SnModeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "NullFile";
        return new ShellNewDraft
        {
            Extension = SnExtBox.Text.Trim(),
            DisplayName = SnNameBox.Text.Trim(),
            Mode = mode,
            Value = SnValueBox.Text.Trim(),
            IconPath = string.IsNullOrWhiteSpace(SnIconBox.Text) ? null : SnIconBox.Text.Trim(),
        };
    }

    public SendToDraft BuildSendToDraft() => new()
    {
        DisplayName = StNameBox.Text.Trim(),
        TargetPath = StTargetBox.Text.Trim(),
        Arguments = StArgsBox.Text.Trim(),
        IconPath = string.IsNullOrWhiteSpace(StIconBox.Text) ? null : StIconBox.Text.Trim(),
    };

    private void OnParentOnlyToggled(object sender, RoutedEventArgs e)
    {
        VerbCommandBox.IsEnabled = VerbParentOnlyBox.IsChecked != true;
    }

    private void OnBrowseExeClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择目标程序",
            Filter = "可执行文件 (*.exe;*.bat;*.cmd;*.ps1)|*.exe;*.bat;*.cmd;*.ps1|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true)
            VerbCommandBox.Text = $"\"{dlg.FileName}\" \"%1\"";
    }

    private void OnPickIconClick(object sender, RoutedEventArgs e)
    {
        var dlg = new IconPickerDialog(_icons, VerbIconBox.Text) { Owner = this };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.SelectedExpression))
            VerbIconBox.Text = dlg.SelectedExpression;
    }

    private void OnBrowseSendToClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择发送到目标程序",
            Filter = "可执行文件 (*.exe;*.bat;*.cmd)|*.exe;*.bat;*.cmd|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true)
        {
            StTargetBox.Text = dlg.FileName;
            if (string.IsNullOrWhiteSpace(StNameBox.Text))
                StNameBox.Text = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
        }
    }

    private void OnCreateClick(object sender, RoutedEventArgs e)
    {
        var err = _mode switch
        {
            AddEntryMode.RootVerb or AddEntryMode.ChildVerb when string.IsNullOrWhiteSpace(VerbNameBox.Text) => "请输入 Verb 键名。",
            AddEntryMode.ShellNew when string.IsNullOrWhiteSpace(SnExtBox.Text) => "请输入文件扩展名（例如 .md）。",
            AddEntryMode.SendTo when string.IsNullOrWhiteSpace(StNameBox.Text) || string.IsNullOrWhiteSpace(StTargetBox.Text) => "请输入显示名称和目标路径。",
            _ => null,
        };
        if (err is not null)
        {
            ErrorText.Text = err;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
