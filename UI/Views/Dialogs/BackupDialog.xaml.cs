using System.Windows;

namespace RCMenuManager.UI.Views.Dialogs;

public partial class BackupDialog : Window
{
    public BackupDialog()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
