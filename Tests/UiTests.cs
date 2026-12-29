using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using RCMenuManager.Core.Preview;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.UI.ViewModels;
using RCMenuManager.UI.Views.Controls;
using RCMenuManager.UI.Views.Dialogs;
using Xunit;

namespace RCMenuManager.Tests;

public sealed class UiTests
{
    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var t = new Thread(() =>
        {
            try
            {
                EnsureAppResources();
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failure is not null)
            throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static void EnsureAppResources()
    {
        if (Application.Current is null)
        {
            _ = new Application();
            var styles = (ResourceDictionary)Application.LoadComponent(
                new Uri("/RCMenuManager;component/Resources/Styles.xaml", UriKind.Relative));
            Application.Current!.Resources.MergedDictionaries.Add(styles);
        }
    }

    [Fact]
    public void AllViewsAndDialogs_LoadCleanlyInStaWithoutMissingResources()
    {
        RunOnSta(() =>
        {
            var icons = new IconExtractor();
            Assert.NotNull(new TopToolbar());
            Assert.NotNull(new MenuListPane());
            Assert.NotNull(new MenuPreviewPane());
            Assert.NotNull(new EntryInspectorPane());
            Assert.NotNull(new ConfirmDialog());
            Assert.NotNull(new IconPickerDialog(icons));
            Assert.NotNull(new AddEntryDialog(icons, AddEntryMode.RootVerb, "Test"));
            Assert.NotNull(new BackupDialog());
            Assert.NotNull(new PresetDialog());
            Assert.NotNull(new Win11Dialog());
        });
    }

    [Fact]
    public void MenuPreviewPane_BuildsAccessTextShortcutAndFallbackNotice()
    {
        RunOnSta(() =>
        {
            var rows = MenuPreviewBuilder.BuildFallback(new[]
            {
                new MenuEntry
                {
                    Id = "v1",
                    Kind = MenuEntryKind.ClassicVerb,
                    DisplayName = "Open &Edit",
                    CleanDisplayName = "Open Edit",
                    KeyName = "edit",
                    IsDisabled = true,
                },
            }, showExtended: false);

            Assert.True(rows[0].IsNotice);
            Assert.Contains("简化预览", rows[0].Header);

            var mi = MenuPreviewPane.BuildMenuItem(new PreviewRow
            {
                Header = "查看(&V)",
                Shortcut = "Ctrl+Z",
                IsDefault = true,
            }, vm: null);

            Assert.Equal("Ctrl+Z", mi.InputGestureText);
            Assert.Equal(FontWeights.SemiBold, mi.FontWeight);
            var access = Assert.IsType<AccessText>(mi.Header);
            Assert.Equal("查看(_V)", access.Text);
        });
    }

    [Fact]
    public void MenuListViewModel_FiltersByChipsAndSearchText()
    {
        var icons = new IconExtractor();
        var list = new MenuListViewModel();
        var nodes = new[]
        {
            new MenuEntryNodeViewModel(new MenuEntry
            {
                Id = "c1", Kind = MenuEntryKind.ClassicVerb, DisplayName = "Open Code", CleanDisplayName = "Open Code",
                KeyName = "vscode", IsVisibleInShellMenu = true,
            }, icons),
            new MenuEntryNodeViewModel(new MenuEntry
            {
                Id = "e1", Kind = MenuEntryKind.ShellExtension, DisplayName = "UltraISO", CleanDisplayName = "UltraISO",
                KeyName = "UltraISO", Clsid = "{AD392E40-428C-459F-961E-9B147782D099}", IsDisabled = true,
                DisableReason = DisableMechanism.BlockedClsidHkcu,
            }, icons),
        };
        list.ReplaceItems(nodes, null);

        Assert.True(MenuListViewModel.Matches(nodes[1], "AD392E40", MenuFilterMode.ExtensionsAndUwp));
        Assert.True(MenuListViewModel.Matches(nodes[1], null, MenuFilterMode.DisabledOrHidden));
        Assert.False(MenuListViewModel.Matches(nodes[0], null, MenuFilterMode.DisabledOrHidden));
        Assert.True(MenuListViewModel.Matches(nodes[0], "vscode", MenuFilterMode.VisibleInMenu));
    }
}
