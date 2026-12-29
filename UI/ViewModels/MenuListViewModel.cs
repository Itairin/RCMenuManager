using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RCMenuManager.Domain;

namespace RCMenuManager.UI.ViewModels;

/// <summary>
/// Manages the left-pane list: items collection, instant search (Ctrl+F),
/// 5 filter chips, selection tracking by stable <see cref="MenuEntry.Id"/>,
/// and summary badge text.
/// </summary>
public partial class MenuListViewModel : ObservableObject
{
    public ObservableCollection<MenuEntryNodeViewModel> Items { get; } = new();
    public ICollectionView FilteredItems { get; }

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private MenuFilterMode _filterMode = MenuFilterMode.All;

    [ObservableProperty]
    private MenuEntryNodeViewModel? _selectedNode;

    private MenuEntryNodeViewModel? _lastSelected;

    public event Action<MenuEntryNodeViewModel?>? SelectionChanged;
    public event Action<MenuFilterMode>? FilterModeChanged;

    public MenuListViewModel()
    {
        FilteredItems = new ListCollectionView(Items)
        {
            Filter = obj => obj is MenuEntryNodeViewModel node && Matches(node, SearchText, FilterMode),
        };
    }

    partial void OnSearchTextChanged(string value)
    {
        FilteredItems.Refresh();
        OnPropertyChanged(nameof(SummaryText));
    }

    partial void OnFilterModeChanged(MenuFilterMode value)
    {
        FilteredItems.Refresh();
        OnPropertyChanged(nameof(SummaryText));
        FilterModeChanged?.Invoke(value);
    }

    partial void OnSelectedNodeChanged(MenuEntryNodeViewModel? value)
    {
        if (_lastSelected is not null && !ReferenceEquals(_lastSelected, value))
            _lastSelected.IsSelected = false;
        if (value is not null && !value.IsSelected)
            value.IsSelected = true;
        _lastSelected = value;
        SelectionChanged?.Invoke(value);
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void SetFilter(string modeName)
    {
        if (Enum.TryParse<MenuFilterMode>(modeName, ignoreCase: true, out var parsed))
            FilterMode = parsed;
    }

    public string SummaryText
    {
        get
        {
            var shown = FilteredItems.Cast<object>().Count();
            var total = Items.Count;
            return shown == total ? $"共 {total} 项" : $"显示 {shown} / 共 {total} 项";
        }
    }

    public void ReplaceItems(IEnumerable<MenuEntryNodeViewModel> nodes, string? restoreSelectionId)
    {
        Items.Clear();
        foreach (var n in nodes) Items.Add(n);
        FilteredItems.Refresh();
        OnPropertyChanged(nameof(SummaryText));

        var restored = string.IsNullOrEmpty(restoreSelectionId)
            ? null
            : FindById(Items, restoreSelectionId);
        SelectedNode = restored;
    }

    public void SelectById(string? id)
    {
        if (string.IsNullOrEmpty(id)) return;
        var found = FindById(Items, id);
        if (found is not null) SelectedNode = found;
    }

    public static MenuEntryNodeViewModel? FindById(IEnumerable<MenuEntryNodeViewModel> nodes, string id)
    {
        foreach (var n in nodes)
        {
            if (string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase))
                return n;
            var child = FindById(n.Children, id);
            if (child is not null) return child;
        }
        return null;
    }

    public static bool Matches(MenuEntryNodeViewModel node, string? query, MenuFilterMode mode)
    {
        var matchesMode = MatchesFilterMode(node, mode);
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        var matchesQuery = !hasQuery || MatchesText(node, query!.Trim());

        if (matchesMode && matchesQuery) return true;

        // Keep parent visible if any descendant satisfies both filter and query.
        foreach (var child in node.Children)
        {
            if (Matches(child, query, mode)) return true;
        }
        return false;
    }

    private static bool MatchesFilterMode(MenuEntryNodeViewModel node, MenuFilterMode mode) => mode switch
    {
        MenuFilterMode.VisibleInMenu => node.IsVisibleInShellMenu && !node.IsDisabled,
        MenuFilterMode.DisabledOrHidden => node.IsDisabled || node.NotInShellMenu,
        MenuFilterMode.ClassicVerbs => node.Kind == MenuEntryKind.ClassicVerb,
        MenuFilterMode.ExtensionsAndUwp => node.Kind is MenuEntryKind.ShellExtension or MenuEntryKind.PackagedCommand,
        _ => true,
    };

    private static bool MatchesText(MenuEntryNodeViewModel node, string q) =>
        Contains(node.DisplayName, q) ||
        Contains(node.CleanDisplayName, q) ||
        Contains(node.KeyName, q) ||
        Contains(node.CanonicalVerb, q) ||
        Contains(node.Model.Command, q) ||
        Contains(node.Model.ExpandedCommand, q) ||
        Contains(node.RegistryPath, q) ||
        Contains(node.Model.Clsid, q) ||
        Contains(node.Model.DllPath, q) ||
        Contains(node.Model.PackageFullName, q) ||
        Contains(node.Model.AppDisplayName, q) ||
        Contains(node.Model.SourceClassLabel, q);

    private static bool Contains(string? value, string q) =>
        !string.IsNullOrEmpty(value) && value.Contains(q, StringComparison.OrdinalIgnoreCase);
}
