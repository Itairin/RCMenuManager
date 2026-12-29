using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Core.Management;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Platform;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Storage;
using RCMenuManager.UI.Views.Dialogs;

namespace RCMenuManager.UI.ViewModels;

public enum AddEntryMode
{
    RootVerb,
    ChildVerb,
    ShellNew,
    SendTo,
}

public partial class BackupDialogViewModel : ObservableObject
{
    private readonly IBackupManager _backup;
    private readonly IAuditLogStore _audit;

    public ObservableCollection<BackupEntry> Backups { get; } = new();
    public ObservableCollection<AuditRecord> Logs { get; } = new();
    public Func<BackupEntry, Task<bool>>? OnRestoreRequested { get; set; }

    [ObservableProperty] private BackupEntry? _selectedBackup;
    [ObservableProperty] private string _statusText = string.Empty;

    public BackupDialogViewModel(IBackupManager backup, IAuditLogStore audit)
    {
        _backup = backup;
        _audit = audit;
        Reload();
    }

    [RelayCommand]
    public void Reload()
    {
        var logs = _audit.ReadAll();
        Logs.Clear();
        foreach (var l in logs) Logs.Add(l);

        Backups.Clear();
        foreach (var b in _backup.List(logs)) Backups.Add(b);
        StatusText = $"备份 {Backups.Count} 份 · 操作日志 {Logs.Count} 条";
    }

    [RelayCommand]
    private async Task RestoreAsync(BackupEntry? entry)
    {
        var target = entry ?? SelectedBackup;
        if (target is null || OnRestoreRequested is null) return;
        await OnRestoreRequested(target);
        Reload();
    }

    [RelayCommand]
    private void DeleteBackup(BackupEntry? entry)
    {
        var target = entry ?? SelectedBackup;
        if (target is null) return;
        if (!ConfirmDialog.Show("删除备份文件", $"确定永久删除备份文件 {target.FileName}？", confirmText: "删除", isDestructive: true))
            return;
        _backup.Delete(target.FilePath);
        Reload();
    }
}

public partial class PresetItemRowViewModel : ObservableObject
{
    public PresetDefinition Model { get; }
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isApplied;
    [ObservableProperty] private string _statusText;

    public string Scope => Model.Scope;
    public string VerbName => Model.VerbName;
    public string DisplayName => Model.DisplayName;
    public string Description => Model.Description ?? string.Empty;
    public string Command => Model.Command;

    public PresetItemRowViewModel(PresetDefinition model, bool isApplied)
    {
        Model = model;
        _isApplied = isApplied;
        _isSelected = isApplied;
        _statusText = isApplied ? "已存在" : "未添加";
    }
}

public partial class PresetDialogViewModel : ObservableObject
{
    private readonly PresetManager _presets;
    public ObservableCollection<PresetItemRowViewModel> Items { get; } = new();

    [ObservableProperty] private string _summaryText = string.Empty;
    [ObservableProperty] private string _resultText = string.Empty;

    public int AppliedCount { get; private set; }
    public int ErrorCount { get; private set; }

    public PresetDialogViewModel(PresetManager presets)
    {
        _presets = presets;
        Reload();
    }

    private void Reload()
    {
        Items.Clear();
        var applied = 0;
        foreach (var p in _presets.Load().Presets)
        {
            var exists = _presets.IsApplied(p);
            if (exists) applied++;
            Items.Add(new PresetItemRowViewModel(p, exists));
        }
        SummaryText = $"共 {Items.Count} 项 · 已存在 {applied} 项（已自动勾选）";
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var i in Items) i.IsSelected = true;
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var i in Items) i.IsSelected = false;
    }

    [RelayCommand]
    private void ApplySelected()
    {
        var applied = 0;
        var skipped = 0;
        var errors = 0;

        foreach (var row in Items.Where(i => i.IsSelected))
        {
            try
            {
                _presets.Apply(row.Model, overwrite: false);
                row.IsApplied = true;
                row.StatusText = "已添加";
                applied++;
            }
            catch (PresetConflictException)
            {
                row.IsApplied = true;
                row.StatusText = "已存在";
                skipped++;
            }
            catch (Exception ex)
            {
                row.StatusText = $"失败：{ex.Message}";
                errors++;
            }
        }

        AppliedCount += applied;
        ErrorCount += errors;
        ResultText = $"新增 {applied} 项 · 已存在跳过 {skipped} 项 · 失败 {errors} 项";
    }
}

public partial class Win11DialogViewModel : ObservableObject
{
    private readonly Win11MenuManager _manager;
    private readonly WinVersionDetector _version;
    private readonly PackagedAppScanner _packaged;
    private readonly MenuMutationService _mutations;
    private readonly IRegistryStore _store;
    private readonly WriteTransactionService _tx;
    private readonly Func<RegistryLocation, PendingElevationAction, Task<bool>> _ensureAdmin;

    public ObservableCollection<BlockedExtensionEntry> BlockedItems { get; } = new();
    public ObservableCollection<MenuEntry> PackagedCommands { get; } = new();

    [ObservableProperty] private bool _isModernMenuEnabled;
    [ObservableProperty] private string _newClsidInput = string.Empty;
    [ObservableProperty] private string _newClsidReason = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;

    public bool IsWindows11 => _version.IsWindows11;
    public string OsVersionText => $"{_version.ProductName} (Build {_version.BuildNumber})";
    public bool AnyChanged { get; private set; }

    public Win11DialogViewModel(
        Win11MenuManager manager,
        WinVersionDetector version,
        PackagedAppScanner packaged,
        MenuMutationService mutations,
        IRegistryStore store,
        WriteTransactionService tx,
        Func<RegistryLocation, PendingElevationAction, Task<bool>> ensureAdmin)
    {
        _manager = manager;
        _version = version;
        _packaged = packaged;
        _mutations = mutations;
        _store = store;
        _tx = tx;
        _ensureAdmin = ensureAdmin;
        _isModernMenuEnabled = _manager.IsModernMenuEnabled;
        Reload();
    }

    [RelayCommand]
    public void Reload()
    {
        IsModernMenuEnabled = _manager.IsModernMenuEnabled;
        BlockedItems.Clear();
        foreach (var b in _manager.GetBlockedList()) BlockedItems.Add(b);

        PackagedCommands.Clear();
        foreach (var p in _packaged.ScanAllPackages()) PackagedCommands.Add(p);

        StatusText = $"当前：{(IsModernMenuEnabled ? "Win11 新式菜单" : "经典菜单")} · 已屏蔽 {BlockedItems.Count} 项 · 发现 UWP/MSIX 命令 {PackagedCommands.Count} 项";
    }

    [RelayCommand]
    private void ToggleMenuStyle()
    {
        var targetModern = !_manager.IsModernMenuEnabled;
        var label = targetModern ? "恢复 Win11 新式菜单" : "切换为经典右键菜单";
        if (!ConfirmDialog.Show(
            label,
            "此设置通过 HKCU CLSID {86ca1aa0-34aa-4e8b-a509-50c905bae2a2} 实现（实验性，系统大版本更新后可能变化）。\n操作会自动备份并记录日志，重启资源管理器后生效。",
            confirmText: "确定切换", isDestructive: false)) return;

        try
        {
            _manager.SetModernMenuEnabled(targetModern);
            AnyChanged = true;
            Reload();
        }
        catch (Exception ex)
        {
            StatusText = $"切换失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void AddBlockedClsid()
    {
        var norm = MenuEntry.NormalizeClsid(NewClsidInput);
        if (norm is null)
        {
            StatusText = "请输入有效的 CLSID（格式如 {XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX}）。";
            return;
        }
        try
        {
            _manager.BlockClsid(norm, NewClsidReason.Trim(), RegistryHive.CurrentUser);
            NewClsidInput = string.Empty;
            NewClsidReason = string.Empty;
            AnyChanged = true;
            Reload();
        }
        catch (Exception ex)
        {
            StatusText = $"添加屏蔽失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task UnblockAsync(BlockedExtensionEntry? entry)
    {
        if (entry is null) return;
        var subKey = entry.Hive == RegistryHive.LocalMachine
            ? ShellExtensionScanner.BlockedSubKeyHklm
            : ShellExtensionScanner.BlockedSubKeyHkcu;
        var loc = new RegistryLocation(entry.Hive, subKey);

        if (!await _ensureAdmin(loc, new PendingElevationAction
            {
                Kind = PendingActionKinds.UnblockClsid,
                KeyName = entry.FriendlyName,
                Clsid = entry.Clsid,
            })) return;

        try
        {
            _manager.UnblockClsid(entry.Clsid, entry.Hive);
            AnyChanged = true;
            Reload();
        }
        catch (Exception ex)
        {
            StatusText = $"解除屏蔽失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void TogglePackagedBlock(MenuEntry? entry)
    {
        if (entry is null || !entry.HasClsid) return;
        try
        {
            _mutations.SetClsidBlocked(entry.Clsid!, !entry.IsBlockedInHkcu, RegistryHive.CurrentUser, "Win11", entry.CleanDisplayName);
            AnyChanged = true;
            Reload();
        }
        catch (Exception ex)
        {
            StatusText = $"操作失败：{ex.Message}";
        }
    }
}
