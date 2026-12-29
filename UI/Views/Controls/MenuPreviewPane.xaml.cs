using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RCMenuManager.Core.Preview;
using RCMenuManager.Domain;
using RCMenuManager.UI.ViewModels;

namespace RCMenuManager.UI.Views.Controls;

public partial class MenuPreviewPane : UserControl
{
    public MenuPreviewPane()
    {
        InitializeComponent();
    }

    private void OnOpenPreviewClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement target)
            ShowPopup(target, PlacementMode.Bottom);
    }

    private void OnSurfaceRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement target)
            ShowPopup(target, PlacementMode.MousePoint);
    }

    private void ShowPopup(FrameworkElement target, PlacementMode placement)
    {
        if (DataContext is not MainShellViewModel vm) return;
        var rows = vm.BuildPreviewRows();
        var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
        PopulateMenu(menu.Items, rows, vm);
        menu.IsOpen = true;
    }

    internal static void PopulateMenu(ItemCollection target, IReadOnlyList<PreviewRow> rows, MainShellViewModel? vm)
    {
        target.Clear();
        foreach (var row in rows)
        {
            if (row.Kind == PreviewRowKind.Separator)
            {
                target.Add(new Separator());
                continue;
            }
            target.Add(BuildMenuItem(row, vm));
        }
    }

    internal static MenuItem BuildMenuItem(PreviewRow row, MainShellViewModel? vm)
    {
        var mi = new MenuItem
        {
            Header = BuildHeader(row),
            IsEnabled = row.IsEnabled,
            FontWeight = row.IsDefault ? FontWeights.SemiBold : FontWeights.Normal,
        };

        // Strict icon priority: shell bitmap > checkmark > entry icon.
        if (row.ShellIcon is not null)
        {
            mi.Icon = new Image { Source = row.ShellIcon, Width = 16, Height = 16 };
        }
        else if (row.IsChecked)
        {
            mi.Icon = new TextBlock { Text = "✓", FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        }
        else if (row.EntryIcon is not null)
        {
            mi.Icon = new Image { Source = row.EntryIcon, Width = 16, Height = 16 };
        }

        if (!string.IsNullOrEmpty(row.Shortcut))
            mi.InputGestureText = row.Shortcut;

        if (row.CanSelect && vm is not null)
        {
            var id = row.EntryId;
            mi.Click += (_, _) => vm.SelectPreviewEntryCommand.Execute(id);
        }

        if (row.HasChildren)
        {
            foreach (var child in row.Children)
            {
                if (child.Kind == PreviewRowKind.Separator)
                    mi.Items.Add(new Separator());
                else
                    mi.Items.Add(BuildMenuItem(child, vm));
            }
        }

        return mi;
    }

    internal static object BuildHeader(PreviewRow row)
    {
        var accessText = new AccessText
        {
            Text = MenuTextNormalizer.ToAccessText(row.Header),
            FontStyle = row.IsNotice ? FontStyles.Italic : FontStyles.Normal,
        };

        if (string.IsNullOrEmpty(row.Badge))
            return accessText;

        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(accessText);
        panel.Children.Add(new TextBlock
        {
            Text = $" [{row.Badge}]",
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        });
        return panel;
    }
}
