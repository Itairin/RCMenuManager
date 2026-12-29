using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Shell;

namespace RCMenuManager.UI.ViewModels;

/// <summary>
/// Tree row ViewModel wrapping a unified <see cref="MenuEntry"/> (classic verb,
/// COM shellex handler, Win11 MSIX command, ShellNew template, SendTo shortcut,
/// or Explorer built-in item).
/// </summary>
public partial class MenuEntryNodeViewModel : ObservableObject
{
    public MenuEntry Model { get; }
    public ObservableCollection<MenuEntryNodeViewModel> Children { get; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private ImageSource? _icon;

    public MenuEntryNodeViewModel(
        MenuEntry model,
        IconExtractor icons,
        IReadOnlyDictionary<string, ImageSource>? shellIconsById = null)
    {
        Model = model;
        Children = new ObservableCollection<MenuEntryNodeViewModel>(
            model.Children.Select(c => new MenuEntryNodeViewModel(c, icons, shellIconsById)));

        ImageSource? shellIcon = null;
        shellIconsById?.TryGetValue(model.Id, out shellIcon);
        Icon = shellIcon
            ?? icons.Resolve(model.IconExpression, 24)
            ?? (model.Kind == MenuEntryKind.SendTo ? icons.ResolveForFile(model.FilePath, 24) : null);
    }

    public string Id => Model.Id;
    public MenuEntryKind Kind => Model.Kind;
    public string DisplayName => Model.DisplayName;
    public string CleanDisplayName => string.IsNullOrEmpty(Model.CleanDisplayName) ? Model.DisplayName : Model.CleanDisplayName;
    public string KeyName => Model.KeyName;
    public string? CanonicalVerb => Model.CanonicalVerb;
    public string RegistryPath => Model.RegistryPath;
    public string OriginBadge => Model.Origin.Badge;
    public string OriginDetail => Model.Origin.Detail;
    public bool HasOriginBadge => !string.IsNullOrEmpty(Model.Origin.Badge);
    public bool IsDisabled => Model.IsDisabled;
    public bool IsExtended => Model.IsExtended;
    public bool NotInShellMenu => Model.NotInShellMenu;
    public bool IsVisibleInShellMenu => Model.IsVisibleInShellMenu;
    public bool IsNameInferred => Model.HasNoStoredLabel;
    public bool HasShadowed => Model.ShadowedLocations.Count > 0;
    public bool HasChildren => Children.Count > 0;
    public bool IsReadOnly => Model.Kind == MenuEntryKind.ExplorerBuiltIn;

    public string SecondaryLabel
    {
        get
        {
            if (Model.Kind == MenuEntryKind.ShellExtension && !string.IsNullOrEmpty(Model.Clsid))
                return Model.KeyName.Trim().StartsWith('{') ? Model.SourceClassLabel ?? string.Empty : Model.KeyName.Trim();
            if (Model.Kind == MenuEntryKind.PackagedCommand)
                return Model.AppDisplayName ?? Model.KeyName;
            return Model.KeyName;
        }
    }

    public string FlagsText
    {
        get
        {
            var parts = new List<string>(4);
            if (Model.IsExtended) parts.Add("Shift");
            if (Model.HasLuaShield) parts.Add("UAC");
            if (Model.IsSharedCommandStore) parts.Add("共享");
            if (HasShadowed) parts.Add("多处同名");
            if (Model.IsSystemCritical) parts.Add("系统");
            if (Model.Position?.Equals("Top", StringComparison.OrdinalIgnoreCase) == true) parts.Add("置顶");
            if (Model.Position?.Equals("Bottom", StringComparison.OrdinalIgnoreCase) == true) parts.Add("置底");
            if (Model.HasDelegateExecute) parts.Add("COM代理");
            if (Model.HasVelocityCondition && !Model.IsDisabled) parts.Add("频率控制");
            if (!string.IsNullOrEmpty(Model.SourceClassLabel) && Model.Kind is MenuEntryKind.ClassicVerb or MenuEntryKind.ShellExtension)
                parts.Add(Model.SourceClassLabel);
            return string.Join(" · ", parts);
        }
    }

    public string StatusBadgeText => Model.DisableReason switch
    {
        DisableMechanism.BlockedClsidHkcu => "已屏蔽(HKCU)",
        DisableMechanism.BlockedClsidHklm => "已屏蔽(HKLM)",
        DisableMechanism.PerScopeRenamed => "已禁用(当前项)",
        DisableMechanism.VelocityHidden => "已隐藏(Velocity)",
        DisableMechanism.LegacyDisable => "已禁用",
        DisableMechanism.ProgrammaticAccessOnly => "已隐藏",
        DisableMechanism.HiddenFileAttribute => "已隐藏",
        _ => Model.NotInShellMenu ? "未在菜单显示" : string.Empty,
    };

    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadgeText);
    public double RowOpacity => Model.IsDisabled ? 0.58 : (Model.NotInShellMenu && Model.Kind != MenuEntryKind.ShellNew && Model.Kind != MenuEntryKind.SendTo ? 0.78 : 1.0);
}
