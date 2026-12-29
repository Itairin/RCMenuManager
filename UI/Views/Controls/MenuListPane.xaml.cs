using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RCMenuManager.UI.ViewModels;

namespace RCMenuManager.UI.Views.Controls;

public partial class MenuListPane : UserControl
{
    public MenuListPane()
    {
        InitializeComponent();
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnTreeSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is MainShellViewModel vm)
            vm.MenuList.SelectedNode = e.NewValue as MenuEntryNodeViewModel;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            e.Handled = true;
        }
    }
}
