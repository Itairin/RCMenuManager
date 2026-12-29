using System.Windows;

namespace RCMenuManager.UI.Views.Dialogs;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public static bool Show(
        string title,
        string message,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDestructive = false)
    {
        var dlg = new ConfirmDialog
        {
            Title = title,
            Owner = Application.Current?.MainWindow is { IsVisible: true } owner ? owner : null,
        };
        if (dlg.Owner is null) dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.TitleBlock.Text = title;
        dlg.MessageBlock.Text = message;
        dlg.ConfirmBtn.Content = confirmText;
        dlg.CancelBtn.Content = cancelText;
        if (isDestructive)
        {
            if (Application.Current?.TryFindResource("DangerButton") is Style danger)
                dlg.ConfirmBtn.Style = danger;
            dlg.CancelBtn.IsDefault = true;
        }
        else
        {
            if (Application.Current?.TryFindResource("AccentButton") is Style accent)
                dlg.ConfirmBtn.Style = accent;
            dlg.ConfirmBtn.IsDefault = true;
        }
        return dlg.ShowDialog() == true;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
