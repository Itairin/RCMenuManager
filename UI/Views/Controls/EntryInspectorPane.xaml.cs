using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RCMenuManager.UI.ViewModels;
using RCMenuManager.UI.Views.Dialogs;

namespace RCMenuManager.UI.Views.Controls;

public partial class EntryInspectorPane : UserControl
{
    public EntryInspectorPane()
    {
        InitializeComponent();
    }

    private void OnBrowseCommandExeClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainShellViewModel vm) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择执行程序",
            Filter = "可执行文件 (*.exe;*.bat;*.cmd;*.ps1)|*.exe;*.bat;*.cmd;*.ps1|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog() == true)
            vm.Inspector.DraftCommand = $"\"{dlg.FileName}\" \"%1\"";
    }

    private void OnPickIconClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainShellViewModel vm) return;
        var dlg = new IconPickerDialog(vm.Icons, vm.Inspector.DraftIcon)
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.SelectedExpression))
            vm.Inspector.DraftIcon = dlg.SelectedExpression;
    }
}
