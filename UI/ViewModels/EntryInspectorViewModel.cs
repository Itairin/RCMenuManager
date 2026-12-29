using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using RCMenuManager.Domain;

namespace RCMenuManager.UI.ViewModels;

/// <summary>
/// Unified inspector and editor ViewModel for ALL 6 <see cref="MenuEntryKind"/> types,
/// including dirty-state tracking and the expandable Raw Registry Values editor.
/// </summary>
public partial class EntryInspectorViewModel : ObservableObject
{
    [ObservableProperty]
    private MenuEntryNodeViewModel? _selected;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private bool _isDirty;

    // Classic verb draft
    [ObservableProperty] private string _draftDisplayName = string.Empty;
    [ObservableProperty] private string _draftCommand = string.Empty;
    [ObservableProperty] private string _draftIcon = string.Empty;
    [ObservableProperty] private string _draftPosition = "Default";
    [ObservableProperty] private bool _draftExtended;
    [ObservableProperty] private bool _draftLuaShield;
    [ObservableProperty] private string _draftAppliesTo = string.Empty;
    [ObservableProperty] private bool _draftSeparatorBefore;
    [ObservableProperty] private bool _draftSeparatorAfter;
    [ObservableProperty] private bool _draftExpandString;

    // ShellNew draft
    [ObservableProperty] private string _draftShellNewMode = "NullFile";
    [ObservableProperty] private string _draftShellNewValue = string.Empty;

    // SendTo draft
    [ObservableProperty] private string _draftSendToTarget = string.Empty;
    [ObservableProperty] private string _draftSendToArgs = string.Empty;

    // Raw Registry Values editor
    public ObservableCollection<RawValueRowViewModel> RawValues { get; } = new();
    [ObservableProperty] private string _newRawName = string.Empty;
    [ObservableProperty] private RegistryValueKind _newRawKind = RegistryValueKind.String;
    [ObservableProperty] private string _newRawValue = string.Empty;

    public RegistryValueKind[] SupportedRawKinds { get; } =
    {
        RegistryValueKind.String,
        RegistryValueKind.ExpandString,
        RegistryValueKind.DWord,
        RegistryValueKind.QWord,
        RegistryValueKind.MultiString,
        RegistryValueKind.Binary,
    };

    public bool HasSelected => Selected is not null;
    public MenuEntry? Entry => Selected?.Model;
    public MenuEntryKind? Kind => Entry?.Kind;

    public bool IsClassicVerb => Kind == MenuEntryKind.ClassicVerb;
    public bool IsShellExtension => Kind == MenuEntryKind.ShellExtension;
    public bool IsPackagedCommand => Kind == MenuEntryKind.PackagedCommand;
    public bool IsShellNew => Kind == MenuEntryKind.ShellNew;
    public bool IsSendTo => Kind == MenuEntryKind.SendTo;
    public bool IsExplorerBuiltIn => Kind == MenuEntryKind.ExplorerBuiltIn;

    public bool CanEditProperties => Entry?.CanEditProperties ?? false;
    public bool CanEditCommand => Entry?.CanEditCommand ?? false;
    public bool CanToggleEnable => Entry?.CanToggleEnable ?? false;
    public bool CanTogglePerScope => Entry?.CanTogglePerScope ?? false;
    public bool CanDelete => Entry?.CanDelete ?? false;
    public bool CanAddChild => Entry?.CanAddChild ?? false;
    public bool CanEditRawValues => Entry?.CanEditRawValues ?? false;

    public string ToggleButtonText => Entry is null ? "启用/禁用" : Entry.IsDisabled ? "启用" : "禁用";
    public string PerScopeToggleText => Entry?.IsPerScopeDisabled == true ? "恢复当前作用域" : "仅当前作用域禁用";
    public string GlobalBlockText => Entry?.IsBlockedGlobally == true ? "解除全局屏蔽" : "全局屏蔽 (免提权)";
    public string ShadowedSummary => Entry is { ShadowedLocations.Count: > 0 }
        ? "注意：该名称同时存在于以下位置（被当前项覆盖）：\n" + string.Join("\n", Entry.ShadowedLocations.Select(l => "· " + l.FullPath))
        : string.Empty;
    public bool HasShadowedLocations => Entry is { ShadowedLocations.Count: > 0 };

    public string DisableExplanation => Entry?.DisableReason switch
    {
        DisableMechanism.BlockedClsidHkcu => "已在当前用户 Shell Extensions\\Blocked 中屏蔽（HKCU，免管理员权限）。重启资源管理器后生效。",
        DisableMechanism.BlockedClsidHklm => "已在系统级 Shell Extensions\\Blocked 中屏蔽（HKLM）。解除屏蔽需要管理员权限。",
        DisableMechanism.PerScopeRenamed => "已通过重命名注册表键（-ContextMenuHandlers / -ShellNew）在当前作用域禁用。",
        DisableMechanism.VelocityHidden => "注册表设置了 HideBasedOnVelocityId 隐藏标记。点击「启用」将转换为 ShowBasedOnVelocityId 强制显示。",
        DisableMechanism.LegacyDisable => "注册表设置了 LegacyDisable 禁用标记。",
        DisableMechanism.ProgrammaticAccessOnly => "注册表设置了 ProgrammaticAccessOnly 隐藏标记（仅程序调用）。",
        DisableMechanism.HiddenFileAttribute => "该 SendTo 文件已设置隐藏属性（Hidden），菜单中不显示。",
        _ => string.Empty,
    };

    public bool HasDisableExplanation => !string.IsNullOrEmpty(DisableExplanation);
    public bool HasDllPath => !string.IsNullOrWhiteSpace(Entry?.DllPath);
    public bool HasPackageFolder => !string.IsNullOrWhiteSpace(Entry?.ManifestPath) && File.Exists(Entry.ManifestPath);
    public bool HasEnvExpansion => Entry is not null
        && !string.IsNullOrEmpty(Entry.ExpandedCommand)
        && !string.Equals(Entry.ExpandedCommand, Entry.Command, StringComparison.Ordinal);

    partial void OnSelectedChanged(MenuEntryNodeViewModel? value)
    {
        IsEditing = false;
        IsDirty = false;
        RebuildRawValues(value?.Model);
        RaiseAllComputed();
    }

    partial void OnDraftDisplayNameChanged(string value) => MarkDirty();
    partial void OnDraftCommandChanged(string value) => MarkDirty();
    partial void OnDraftIconChanged(string value) => MarkDirty();
    partial void OnDraftPositionChanged(string value) => MarkDirty();
    partial void OnDraftExtendedChanged(bool value) => MarkDirty();
    partial void OnDraftLuaShieldChanged(bool value) => MarkDirty();
    partial void OnDraftAppliesToChanged(string value) => MarkDirty();
    partial void OnDraftSeparatorBeforeChanged(bool value) => MarkDirty();
    partial void OnDraftSeparatorAfterChanged(bool value) => MarkDirty();
    partial void OnDraftExpandStringChanged(bool value) => MarkDirty();
    partial void OnDraftShellNewModeChanged(string value) => MarkDirty();
    partial void OnDraftShellNewValueChanged(string value) => MarkDirty();
    partial void OnDraftSendToTargetChanged(string value) => MarkDirty();
    partial void OnDraftSendToArgsChanged(string value) => MarkDirty();

    private void MarkDirty()
    {
        if (IsEditing) IsDirty = true;
    }

    public void BeginEdit()
    {
        if (Entry is null || !Entry.CanEditProperties) return;

        // Assign backing fields before turning IsEditing on so IsDirty starts clean.
        IsEditing = false;
        DraftDisplayName = Entry.Kind == MenuEntryKind.ShellNew
            ? Entry.CleanDisplayName
            : Entry.DisplayName;
        DraftCommand = Entry.Command;
        DraftIcon = Entry.IconExpression ?? string.Empty;
        DraftPosition = Entry.Position?.Equals("Top", StringComparison.OrdinalIgnoreCase) == true ? "Top"
            : Entry.Position?.Equals("Bottom", StringComparison.OrdinalIgnoreCase) == true ? "Bottom"
            : "Default";
        DraftExtended = Entry.IsExtended;
        DraftLuaShield = Entry.HasLuaShield;
        DraftAppliesTo = Entry.AppliesTo ?? string.Empty;
        DraftSeparatorBefore = Entry.SeparatorBefore;
        DraftSeparatorAfter = Entry.SeparatorAfter;
        DraftExpandString = Entry.Command.Contains('%');

        DraftShellNewMode = Entry.ShellNewType is "FileName" or "Command" ? Entry.ShellNewType : "NullFile";
        DraftShellNewValue = Entry.ShellNewValue ?? string.Empty;

        DraftSendToTarget = Entry.ShortcutTarget ?? string.Empty;
        DraftSendToArgs = Entry.ShortcutArguments ?? string.Empty;

        IsEditing = true;
        IsDirty = false;
    }

    public void CancelEdit()
    {
        IsEditing = false;
        IsDirty = false;
    }

    public VerbDraft BuildVerbDraft()
    {
        var e = Entry ?? throw new InvalidOperationException("未选中菜单项。");
        return new VerbDraft
        {
            VerbName = e.KeyName,
            DisplayName = DraftDisplayName,
            OriginalDisplayName = e.DisplayName,
            HasInferredName = e.HasNoStoredLabel,
            HasMuiVerb = !string.IsNullOrEmpty(e.MuiVerb),
            Command = DraftCommand,
            UseExpandStringCommand = DraftExpandString,
            IconExpression = string.IsNullOrWhiteSpace(DraftIcon) ? null : DraftIcon.Trim(),
            Position = DraftPosition,
            IsExtended = DraftExtended,
            HasLuaShield = DraftLuaShield,
            AppliesTo = string.IsNullOrWhiteSpace(DraftAppliesTo) ? null : DraftAppliesTo.Trim(),
            SeparatorBefore = DraftSeparatorBefore,
            SeparatorAfter = DraftSeparatorAfter,
            IsParentOnly = e.IsParentOnly,
        };
    }

    public ShellNewDraft BuildShellNewDraft()
    {
        var e = Entry ?? throw new InvalidOperationException("未选中菜单项。");
        return new ShellNewDraft
        {
            Extension = e.KeyName,
            DisplayName = DraftDisplayName,
            Mode = DraftShellNewMode,
            Value = DraftShellNewValue,
            IconPath = string.IsNullOrWhiteSpace(DraftIcon) ? null : DraftIcon.Trim(),
        };
    }

    public SendToDraft BuildSendToDraft() => new()
    {
        DisplayName = DraftDisplayName,
        TargetPath = DraftSendToTarget,
        Arguments = DraftSendToArgs,
        IconPath = string.IsNullOrWhiteSpace(DraftIcon) ? null : DraftIcon.Trim(),
    };

    public void OpenDllFolder()
    {
        var path = Entry?.DllPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim('"'));
        RevealInExplorer(expanded);
    }

    public void OpenPackageFolder()
    {
        var path = Entry?.ManifestPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        RevealInExplorer(path);
    }

    public void OpenSendToFileFolder()
    {
        var path = Entry?.FilePath;
        if (string.IsNullOrWhiteSpace(path)) return;
        RevealInExplorer(path);
    }

    public void OpenInRegedit()
    {
        var loc = Entry?.Location;
        if (loc is null) return;
        try
        {
            Microsoft.Win32.Registry.SetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit",
                "LastKey",
                loc.Value.FullLongPath);
            Process.Start(new ProcessStartInfo { FileName = "regedit.exe", UseShellExecute = true });
        }
        catch
        {
            // Non-fatal if regedit is blocked by policy.
        }
    }

    private static void RevealInExplorer(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"/select,\"{filePath}\"", UseShellExecute = true });
            else if (Directory.Exists(filePath))
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{filePath}\"", UseShellExecute = true });
        }
        catch
        {
            // Non-fatal shell launch failure.
        }
    }

    private void RebuildRawValues(MenuEntry? entry)
    {
        RawValues.Clear();
        if (entry is null) return;
        foreach (var raw in entry.RawValues)
            RawValues.Add(new RawValueRowViewModel(raw));
    }

    private void RaiseAllComputed()
    {
        OnPropertyChanged(nameof(HasSelected));
        OnPropertyChanged(nameof(Entry));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(IsClassicVerb));
        OnPropertyChanged(nameof(IsShellExtension));
        OnPropertyChanged(nameof(IsPackagedCommand));
        OnPropertyChanged(nameof(IsShellNew));
        OnPropertyChanged(nameof(IsSendTo));
        OnPropertyChanged(nameof(IsExplorerBuiltIn));
        OnPropertyChanged(nameof(CanEditProperties));
        OnPropertyChanged(nameof(CanEditCommand));
        OnPropertyChanged(nameof(CanToggleEnable));
        OnPropertyChanged(nameof(CanTogglePerScope));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanAddChild));
        OnPropertyChanged(nameof(CanEditRawValues));
        OnPropertyChanged(nameof(ToggleButtonText));
        OnPropertyChanged(nameof(PerScopeToggleText));
        OnPropertyChanged(nameof(GlobalBlockText));
        OnPropertyChanged(nameof(ShadowedSummary));
        OnPropertyChanged(nameof(HasShadowedLocations));
        OnPropertyChanged(nameof(DisableExplanation));
        OnPropertyChanged(nameof(HasDisableExplanation));
        OnPropertyChanged(nameof(HasDllPath));
        OnPropertyChanged(nameof(HasPackageFolder));
        OnPropertyChanged(nameof(HasEnvExpansion));
    }
}
