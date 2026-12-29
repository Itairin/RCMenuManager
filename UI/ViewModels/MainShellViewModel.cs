using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Core.Management;
using RCMenuManager.Core.Preview;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Platform;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.Infrastructure.Storage;
using RCMenuManager.UI.Views.Dialogs;

namespace RCMenuManager.UI.ViewModels;

/// <summary>
/// Top-level coordinator ViewModel. Delegates list filtering to <see cref="MenuList"/>
/// and item editing/raw-values to <see cref="Inspector"/> so no single file becomes
/// a god-class.
/// </summary>
public partial class MainShellViewModel : ObservableObject
{
    private readonly IRegistryStore _store;
    private readonly ClassicVerbScanner _verbScanner;
    private readonly ShellExtensionScanner _shellexScanner;
    private readonly PackagedAppScanner _packagedScanner;
    private readonly ShellNewScanner _shellNewScanner;
    private readonly SendToScanner _sendToScanner;
    private readonly MenuReconciler _reconciler;
    private readonly EntryOriginClassifier _originClassifier;
    private readonly WriteTransactionService _tx;
    private readonly MenuMutationService _mutations;
    private readonly Win11MenuManager _win11;
    private readonly PresetManager _presets;
    private readonly IBackupManager _backup;
    private readonly IAuditLogStore _audit;
    private readonly ISettingsStore _settings;
    private readonly PendingElevationStore _pendingStore;
    private readonly IShellMenuInspector _shellInspector;
    private readonly IconExtractor _icons;
    private readonly FileDropAnalyzer _dropAnalyzer;
    private readonly WinVersionDetector _winVersion;

    private bool _restoring;
    private int _loadVersion;
    private CancellationTokenSource? _loadCts;
    private Dictionary<string, MenuEntry> _entriesById = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ImageSource> _shellIconsById = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ReconciledPreviewLink> _lastLiveLinks = Array.Empty<ReconciledPreviewLink>();
    private bool _lastHadLiveSnapshot;

    public MenuListViewModel MenuList { get; } = new();
    public EntryInspectorViewModel Inspector { get; } = new();
    public WinVersionDetector VersionInfo => _winVersion;
    public IconExtractor Icons => _icons;
    public bool IsAdministrator { get; }
    public string ElevationBadgeText => IsAdministrator ? "管理员" : "普通权限";

    public ObservableCollection<ScopeOptionViewModel> Scopes { get; } = new();

    [ObservableProperty] private ScopeOptionViewModel? _selectedScope;
    [ObservableProperty] private DropTargetContext? _dropTarget;
    [ObservableProperty] private string _customExtensionInput = string.Empty;
    [ObservableProperty] private bool _showExtended;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isDragOver;
    [ObservableProperty] private string _statusText = "就绪";
    [ObservableProperty] private string? _errorBanner;
    [ObservableProperty] private bool _needsExplorerRestart;
    [ObservableProperty] private string _restartHintText = "部分 COM / Win11 UWP 项更改后需要重启资源管理器才能完全生效。";

    public bool HasDropTarget => DropTarget is not null;
    public bool CanAddRootEntry => SelectedScope?.Scope.Kind is not ScopeKind.AllFilesystemObjects;

    public string AddButtonText => SelectedScope?.Scope.Kind switch
    {
        ScopeKind.ShellNew => "新增新建项",
        ScopeKind.SendTo => "新增发送到",
        _ => "新增菜单项",
    };

    public string? PendingScopeId { get; set; }
    public bool ResumePendingAction { get; set; }

    public MainShellViewModel(
        IRegistryStore store,
        ClassicVerbScanner verbScanner,
        ShellExtensionScanner shellexScanner,
        PackagedAppScanner packagedScanner,
        ShellNewScanner shellNewScanner,
        SendToScanner sendToScanner,
        MenuReconciler reconciler,
        EntryOriginClassifier originClassifier,
        WriteTransactionService tx,
        MenuMutationService mutations,
        Win11MenuManager win11,
        PresetManager presets,
        IBackupManager backup,
        IAuditLogStore audit,
        ISettingsStore settings,
        PendingElevationStore pendingStore,
        IShellMenuInspector shellInspector,
        IconExtractor icons,
        FileDropAnalyzer dropAnalyzer,
        WinVersionDetector winVersion)
    {
        _store = store;
        _verbScanner = verbScanner;
        _shellexScanner = shellexScanner;
        _packagedScanner = packagedScanner;
        _shellNewScanner = shellNewScanner;
        _sendToScanner = sendToScanner;
        _reconciler = reconciler;
        _originClassifier = originClassifier;
        _tx = tx;
        _mutations = mutations;
        _win11 = win11;
        _presets = presets;
        _backup = backup;
        _audit = audit;
        _settings = settings;
        _pendingStore = pendingStore;
        _shellInspector = shellInspector;
        _icons = icons;
        _dropAnalyzer = dropAnalyzer;
        _winVersion = winVersion;

        IsAdministrator = UacService.IsAdministrator();

        // Populate all 9 audited scopes
        Scopes.Add(new ScopeOptionViewModel("所有文件 (*)", ScopeDefinition.AllFiles));
        Scopes.Add(new ScopeOptionViewModel("文件夹 (Directory)", ScopeDefinition.Folder));
        Scopes.Add(new ScopeOptionViewModel("文件夹空白处 (Directory\\Background)", ScopeDefinition.FolderBackground));
        Scopes.Add(new ScopeOptionViewModel("桌面空白处 (Desktop)", ScopeDefinition.Desktop));
        Scopes.Add(new ScopeOptionViewModel("驱动器 (Drive)", ScopeDefinition.Drive));
        Scopes.Add(new ScopeOptionViewModel("文件与文件夹 (AllFilesystemObjects)", ScopeDefinition.AllFilesystemObjects));
        Scopes.Add(new ScopeOptionViewModel("新建菜单 (ShellNew)", ScopeDefinition.ShellNew));
        Scopes.Add(new ScopeOptionViewModel("发送到菜单 (SendTo)", ScopeDefinition.SendTo));

        MenuList.SelectionChanged += node =>
        {
            if (Inspector.IsEditing && Inspector.IsDirty && Inspector.Selected is not null && !ReferenceEquals(Inspector.Selected, node))
            {
                var save = ConfirmDialog.Show(
                    "未保存的更改",
                    $"「{Inspector.Selected.CleanDisplayName}」有未保存的编辑内容。是否放弃这些更改并切换？",
                    confirmText: "放弃更改",
                    cancelText: "继续编辑",
                    isDestructive: true);
                if (!save)
                {
                    MenuList.SelectedNode = Inspector.Selected;
                    return;
                }
            }
            Inspector.Selected = node;
        };

        MenuList.FilterModeChanged += mode =>
        {
            if (_restoring) return;
            _settings.Current.SelectedFilterMode = mode.ToString();
            _settings.Save();
        };

        _restoring = true;
        try
        {
            ShowExtended = _settings.Current.ShowExtended;
            if (Enum.TryParse<MenuFilterMode>(_settings.Current.SelectedFilterMode, out var savedMode))
                MenuList.FilterMode = savedMode;
            SelectedScope = ResolveScopeById(_settings.Current.LastScopeId) ?? Scopes[0];
        }
        finally
        {
            _restoring = false;
        }
    }

    partial void OnShowExtendedChanged(bool value)
    {
        if (_restoring) return;
        _settings.Current.ShowExtended = value;
        _settings.Save();
    }

    partial void OnDropTargetChanged(DropTargetContext? value)
    {
        OnPropertyChanged(nameof(HasDropTarget));
    }

    partial void OnSelectedScopeChanged(ScopeOptionViewModel? value)
    {
        if (value is null) return;
        OnPropertyChanged(nameof(AddButtonText));
        OnPropertyChanged(nameof(CanAddRootEntry));
        if (!_restoring)
        {
            _settings.Current.LastScopeId = value.Scope.ScopeId;
            _settings.Save();
        }
        _ = LoadAsync(value.Scope);
    }

    public void ApplyStartupScope(string scopeId)
    {
        PendingScopeId = scopeId;
        var opt = ResolveScopeById(scopeId);
        if (opt is not null) SelectedScope = opt;
    }

    private ScopeOptionViewModel? ResolveScopeById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var probe = ScopeDefinition.FromScopeId(id);
        var scope = probe.Kind == ScopeKind.FileExtension && !string.IsNullOrEmpty(probe.Extension)
            ? _dropAnalyzer.BuildScopeForExtension(probe.Extension!)
            : probe;

        var existing = Scopes.FirstOrDefault(s => s.Scope.Equals(scope));
        if (existing is not null) return existing;

        if (scope.Kind == ScopeKind.FileExtension)
        {
            var opt = new ScopeOptionViewModel(scope.DisplayName, scope);
            Scopes.Add(opt);
            return opt;
        }
        return null;
    }

    // =====================================================
    // Loading & Preview
    // =====================================================

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (SelectedScope is null) return;
        _packagedScanner.Invalidate();
        _originClassifier.Invalidate();
        _shellInspector.Invalidate();
        await LoadAsync(SelectedScope.Scope);
    }

    public async Task LoadAsync(ScopeDefinition scope)
    {
        var version = Interlocked.Increment(ref _loadVersion);
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        IsLoading = true;
        StatusText = $"正在扫描 {scope.DisplayName} ...";
        var restoreId = Inspector.Selected?.Id;
        var targetPath = DropTarget is not null && DropTarget.Scope.Equals(scope) ? DropTarget.Path : null;

        try
        {
            var token = cts.Token;

            if (scope.Kind == ScopeKind.ShellNew)
            {
                var items = await Task.Run(() => _shellNewScanner.Scan(), token);
                if (version != Volatile.Read(ref _loadVersion)) return;
                ApplyEntries(scope, items, new Dictionary<string, ImageSource>(), Array.Empty<ReconciledPreviewLink>(), false, restoreId);
                return;
            }

            if (scope.Kind == ScopeKind.SendTo)
            {
                var items = await Task.Run(() => _sendToScanner.Scan(), token);
                if (version != Volatile.Read(ref _loadVersion)) return;
                ApplyEntries(scope, items, new Dictionary<string, ImageSource>(), Array.Empty<ReconciledPreviewLink>(), false, restoreId);
                return;
            }

            // Shell context scope: scan classic + shellex + MSIX + live shell menu concurrently!
            var result = await Task.Run(() =>
            {
                var classicTask = Task.Run(() => _verbScanner.Scan(scope), token);
                var shellexTask = Task.Run(() => _shellexScanner.Scan(scope), token);
                var packagedTask = Task.Run(() => _packagedScanner.Scan(scope), token);
                var normTask = Task.Run(() => _shellInspector.TryReadMenu(scope, extendedVerbs: false, targetPath), token);
                var extTask = Task.Run(() => _shellInspector.TryReadMenu(scope, extendedVerbs: true, targetPath), token);

                Task.WaitAll(new Task[] { classicTask, shellexTask, packagedTask, normTask, extTask }, token);
                token.ThrowIfCancellationRequested();

                var normalSnap = normTask.Result;
                var extSnap = extTask.Result;
                var reconciled = _reconciler.Reconcile(
                    scope,
                    classicTask.Result,
                    shellexTask.Result,
                    packagedTask.Result,
                    normalSnap,
                    extSnap,
                    targetPath);

                return (reconciled, HasLive: normalSnap is { Count: > 0 });
            }, token);

            if (version != Volatile.Read(ref _loadVersion)) return;
            ApplyEntries(
                scope,
                result.reconciled.AllEntries,
                result.reconciled.ShellIconsByEntryId,
                result.reconciled.LiveLinks,
                result.HasLive,
                restoreId);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer load.
        }
        catch (Exception ex)
        {
            if (version == Volatile.Read(ref _loadVersion))
            {
                StatusText = $"加载失败：{ex.Message}";
                ReportError($"加载作用域 {scope.DisplayName} 失败：{ex.Message}");
            }
        }
        finally
        {
            if (version == Volatile.Read(ref _loadVersion))
                IsLoading = false;
        }
    }

    private void ApplyEntries(
        ScopeDefinition scope,
        IReadOnlyList<MenuEntry> entries,
        IReadOnlyDictionary<string, ImageSource> shellIcons,
        IReadOnlyList<ReconciledPreviewLink> liveLinks,
        bool hasLiveSnapshot,
        string? restoreId)
    {
        _entriesById = entries
            .SelectMany(Flatten)
            .GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _shellIconsById = new Dictionary<string, ImageSource>(shellIcons, StringComparer.OrdinalIgnoreCase);
        _lastLiveLinks = liveLinks;
        _lastHadLiveSnapshot = hasLiveSnapshot;

        var vms = entries.Select(e => new MenuEntryNodeViewModel(e, _icons, shellIcons)).ToList();
        MenuList.ReplaceItems(vms, restoreId);

        var disabledCount = entries.Count(e => e.IsDisabled);
        var extCount = entries.Count(e => e.Kind is MenuEntryKind.ShellExtension or MenuEntryKind.PackagedCommand);
        var parts = new List<string> { $"{scope.DisplayName} · 共 {entries.Count} 项" };
        if (extCount > 0) parts.Add($"扩展/UWP {extCount} 项");
        if (disabledCount > 0) parts.Add($"已禁用 {disabledCount} 项");
        if (!IsAdministrator) parts.Add("当前未提权");
        StatusText = string.Join(" · ", parts);
    }

    public IReadOnlyList<PreviewRow> BuildPreviewRows()
    {
        if (SelectedScope is null || !SelectedScope.Scope.IsShellContextScope)
            return Array.Empty<PreviewRow>();

        if (_lastHadLiveSnapshot && _lastLiveLinks.Count > 0)
            return MenuPreviewBuilder.BuildFromLive(_lastLiveLinks, _entriesById, _shellIconsById);

        return MenuPreviewBuilder.BuildFallback(
            MenuList.Items.Select(i => i.Model).ToList(),
            ShowExtended,
            _shellIconsById);
    }

    [RelayCommand]
    private void SelectPreviewEntry(string? entryId)
    {
        if (!string.IsNullOrEmpty(entryId))
            MenuList.SelectById(entryId);
    }

    private static IEnumerable<MenuEntry> Flatten(MenuEntry e)
    {
        yield return e;
        foreach (var c in e.Children)
        {
            foreach (var d in Flatten(c))
                yield return d;
        }
    }

    // =====================================================
    // Editing & Mutation Commands
    // =====================================================

    [RelayCommand]
    private void BeginEdit() => Inspector.BeginEdit();

    [RelayCommand]
    private void CancelEdit() => Inspector.CancelEdit();

    [RelayCommand]
    private async Task SaveEditAsync()
    {
        var entry = Inspector.Entry;
        if (entry is null || !Inspector.IsEditing) return;

        try
        {
            ClearError();
            switch (entry.Kind)
            {
                case MenuEntryKind.ClassicVerb when entry.Location is { } verbLoc:
                {
                    if (entry.IsSystemCritical && !ConfirmSystemCritical(entry.KeyName)) return;
                    var draft = Inspector.BuildVerbDraft();
                    var writable = verbLoc.ToWritable();
                    if (!await EnsureAdminAsync(writable, new PendingElevationAction
                        {
                            Kind = PendingActionKinds.SaveVerb,
                            KeyName = entry.KeyName,
                            VerbDraft = draft,
                            IncludeCommand = entry.CanEditCommand,
                        })) return;

                    await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                        _mutations.SaveVerbEdits(writable, ScopeId(), entry.KeyName, draft, entry.CanEditCommand, takeover));
                    Inspector.CancelEdit();
                    StatusText = $"已保存 {entry.KeyName}";
                    await RefreshAsync();
                    break;
                }

                case MenuEntryKind.ShellNew when entry.Location is { } snLoc:
                {
                    var draft = Inspector.BuildShellNewDraft();
                    var writable = snLoc.ToWritable();
                    if (!await EnsureAdminAsync(writable, new PendingElevationAction
                        {
                            Kind = PendingActionKinds.SaveShellNew,
                            KeyName = entry.KeyName,
                            ShellNewDraft = draft,
                        })) return;

                    await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                        _mutations.SaveShellNew(writable, draft, takeover));
                    Inspector.CancelEdit();
                    StatusText = $"已保存新建项 {entry.KeyName}";
                    await RefreshAsync();
                    break;
                }

                case MenuEntryKind.SendTo when !string.IsNullOrEmpty(entry.FilePath):
                {
                    var draft = Inspector.BuildSendToDraft();
                    await Task.Run(() => _mutations.SaveSendTo(entry.FilePath!, draft));
                    Inspector.CancelEdit();
                    StatusText = $"已保存发送到项 {draft.DisplayName}";
                    await RefreshAsync();
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            ReportError($"保存失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ToggleSelectedAsync()
    {
        var entry = Inspector.Entry;
        if (entry is null || !entry.CanToggleEnable) return;

        try
        {
            ClearError();
            switch (entry.Kind)
            {
                case MenuEntryKind.ClassicVerb when entry.Location is { } verbLoc:
                {
                    if (entry.IsSystemCritical && !ConfirmSystemCritical(entry.KeyName)) return;
                    var writable = verbLoc.ToWritable();
                    var enable = entry.IsDisabled;
                    if (!await EnsureAdminAsync(writable, new PendingElevationAction
                        {
                            Kind = PendingActionKinds.ToggleVerb,
                            KeyName = entry.KeyName,
                            Enable = enable,
                        })) return;

                    await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                    {
                        if (enable) _mutations.EnableClassicVerb(writable, ScopeId(), entry.KeyName, takeover);
                        else _mutations.DisableClassicVerb(writable, ScopeId(), entry.KeyName, takeover);
                    });
                    StatusText = enable ? $"已启用 {entry.CleanDisplayName}" : $"已禁用 {entry.CleanDisplayName}";
                    await RefreshAsync();
                    break;
                }

                case MenuEntryKind.ShellExtension:
                case MenuEntryKind.PackagedCommand:
                {
                    await ToggleClsidGlobalBlockAsync(entry);
                    break;
                }

                case MenuEntryKind.ShellNew when entry.Location is { } snLoc:
                {
                    var writable = snLoc.ToWritable();
                    if (!await EnsureAdminAsync(writable, new PendingElevationAction
                        {
                            Kind = PendingActionKinds.ToggleShellNew,
                            KeyName = entry.KeyName,
                        })) return;

                    await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                        _mutations.ToggleShellNew(writable, entry.KeyName, takeover));
                    StatusText = $"已切换新建项 {entry.KeyName}";
                    await RefreshAsync();
                    break;
                }

                case MenuEntryKind.SendTo when !string.IsNullOrEmpty(entry.FilePath):
                {
                    await Task.Run(() => _mutations.ToggleSendTo(entry.FilePath!));
                    StatusText = $"已切换发送到项 {entry.CleanDisplayName}";
                    await RefreshAsync();
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            ReportError($"切换失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ToggleClsidGlobalBlockAsync(MenuEntry? target = null)
    {
        var entry = target ?? Inspector.Entry;
        if (entry is null || !entry.HasClsid) return;

        var block = !entry.IsBlockedGlobally;
        var hive = !block && entry.IsBlockedInHklm && !entry.IsBlockedInHkcu
            ? RegistryHive.LocalMachine
            : RegistryHive.CurrentUser;
        var subKey = hive == RegistryHive.LocalMachine
            ? ShellExtensionScanner.BlockedSubKeyHklm
            : ShellExtensionScanner.BlockedSubKeyHkcu;
        var loc = new RegistryLocation(hive, subKey);

        try
        {
            ClearError();
            if (!await EnsureAdminAsync(loc, new PendingElevationAction
                {
                    Kind = block ? PendingActionKinds.BlockClsid : PendingActionKinds.UnblockClsid,
                    KeyName = entry.CleanDisplayName,
                    Clsid = entry.Clsid,
                })) return;

            await RunWithOptionalAclTakeoverAsync(loc, takeover =>
                _mutations.SetClsidBlocked(entry.Clsid!, block, hive, ScopeId(), entry.CleanDisplayName, takeover));

            NeedsExplorerRestart = true;
            RestartHintText = $"{(block ? "已屏蔽" : "已解除屏蔽")}「{entry.CleanDisplayName}」，重启资源管理器后菜单变化完全生效。";
            StatusText = block ? $"已屏蔽 {entry.CleanDisplayName}（免提权 HKCU）" : $"已解除屏蔽 {entry.CleanDisplayName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError($"屏蔽操作失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task TogglePerScopeShellExtAsync()
    {
        var entry = Inspector.Entry;
        if (entry is null || entry.Kind != MenuEntryKind.ShellExtension || entry.Location is null) return;

        var writable = entry.Location.Value.ToWritable();
        try
        {
            ClearError();
            if (!await EnsureAdminAsync(writable, new PendingElevationAction
                {
                    Kind = PendingActionKinds.ToggleShellExtPerScope,
                    KeyName = entry.KeyName,
                })) return;

            await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                _mutations.ToggleShellExtensionPerScope(writable, ScopeId(), entry.KeyName, takeover));

            NeedsExplorerRestart = true;
            RestartHintText = $"已{(entry.IsPerScopeDisabled ? "恢复" : "禁用")}当前作用域扩展「{entry.CleanDisplayName}」，重启资源管理器后完全生效。";
            StatusText = $"已切换当前作用域状态：{entry.CleanDisplayName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError($"切换作用域状态失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        var entry = Inspector.Entry;
        if (entry is null || !entry.CanDelete) return;

        try
        {
            ClearError();
            switch (entry.Kind)
            {
                case MenuEntryKind.ClassicVerb when entry.Location is { } verbLoc:
                {
                    var removeRefOnly = false;
                    if (entry.IsSharedCommandStore && entry.SubCommandsOwnerLocation is not null)
                    {
                        removeRefOnly = ConfirmDialog.Show(
                            "删除共享命令库子项",
                            $"「{entry.CleanDisplayName}」来自系统共享命令库 CommandStore。\n" +
                            "点击「仅移除引用」只从当前父菜单摘除，不影响其他菜单；\n点击「取消」放弃。",
                            confirmText: "仅移除引用",
                            cancelText: "取消",
                            isDestructive: false);
                        if (!removeRefOnly) return;
                    }
                    else
                    {
                        var risks = new List<string>();
                        if (entry.IsSystemCritical) risks.Add("这是系统关键 verb，删除可能影响资源管理器打开/编辑行为");
                        if (entry.HasDelegateExecute) risks.Add("由 COM 处理器 DelegateExecute 执行");
                        if (entry.ShadowedLocations.Count > 0) risks.Add($"存在 {entry.ShadowedLocations.Count} 处同名的被覆盖项，删除后它们可能会生效");
                        var msg = $"将删除「{entry.CleanDisplayName}」（{entry.KeyName}）。\n删除前会自动生成纯 C# .reg 备份，可在「备份」中完整回滚。";
                        if (risks.Count > 0) msg += "\n\n注意：\n" + string.Join("\n", risks.Select(r => "· " + r));
                        if (!ConfirmDialog.Show("删除菜单项", msg, confirmText: "删除", isDestructive: true)) return;
                    }

                    var targetLoc = removeRefOnly ? entry.SubCommandsOwnerLocation!.Value.ToWritable() : verbLoc.ToWritable();
                    if (!await EnsureAdminAsync(targetLoc, new PendingElevationAction
                        {
                            Kind = PendingActionKinds.DeleteVerb,
                            KeyName = entry.KeyName,
                            RemoveFromSubCommandsOnly = removeRefOnly,
                            SubCommandsOwnerPath = entry.SubCommandsOwnerLocation?.FullPath,
                        })) return;

                    await RunWithOptionalAclTakeoverAsync(targetLoc, takeover =>
                        _mutations.DeleteClassicVerb(
                            verbLoc.ToWritable(), ScopeId(), entry.KeyName,
                            removeRefOnly, entry.SubCommandsOwnerLocation, takeover));
                    StatusText = $"已删除 {entry.CleanDisplayName}";
                    await RefreshAsync();
                    break;
                }

                case MenuEntryKind.ShellExtension when entry.Location is { } extLoc:
                {
                    if (!ConfirmDialog.Show(
                        "删除外壳扩展注册项",
                        $"将删除 {extLoc.FullPath}。\n（提示：只想隐藏建议改用「全局屏蔽 (免提权)」。）\n删除前会自动生成 .reg 备份。",
                        confirmText: "删除", isDestructive: true)) return;

                    var writable = extLoc.ToWritable();
                    if (!await EnsureAdminAsync(writable, new PendingElevationAction
                        {
                            Kind = PendingActionKinds.DeleteShellExt,
                            KeyName = entry.KeyName,
                        })) return;

                    await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                        _mutations.DeleteShellExtension(writable, ScopeId(), entry.KeyName, takeover));
                    NeedsExplorerRestart = true;
                    StatusText = $"已删除扩展注册项 {entry.CleanDisplayName}";
                    await RefreshAsync();
                    break;
                }

                case MenuEntryKind.ShellNew when entry.Location is { } snLoc:
                {
                    if (!ConfirmDialog.Show(
                        "删除新建模板",
                        $"将删除 {snLoc.FullPath}（删除前自动备份 .reg）。",
                        confirmText: "删除", isDestructive: true)) return;
                    var writable = snLoc.ToWritable();
                    if (!await EnsureAdminAsync(writable, new PendingElevationAction
                        {
                            Kind = PendingActionKinds.DeleteShellNew,
                            KeyName = entry.KeyName,
                        })) return;

                    await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                        _mutations.DeleteShellNew(writable, entry.KeyName, takeover));
                    StatusText = $"已删除新建项 {entry.KeyName}";
                    await RefreshAsync();
                    break;
                }

                case MenuEntryKind.SendTo when !string.IsNullOrEmpty(entry.FilePath):
                {
                    if (!ConfirmDialog.Show(
                        "删除发送到快捷方式",
                        $"将删除文件 {entry.FilePath}。",
                        confirmText: "删除", isDestructive: true)) return;
                    await Task.Run(() => _mutations.DeleteSendTo(entry.FilePath!));
                    StatusText = $"已删除发送到项 {entry.CleanDisplayName}";
                    await RefreshAsync();
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            ReportError($"删除失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task AddRootEntryAsync()
    {
        if (SelectedScope is null) return;
        var scope = SelectedScope.Scope;
        var owner = Application.Current?.MainWindow;

        try
        {
            ClearError();
            if (scope.Kind == ScopeKind.ShellNew)
            {
                var dlg = new AddEntryDialog(_icons, AddEntryMode.ShellNew, "新增「新建」模板") { Owner = owner };
                if (dlg.ShowDialog() != true) return;
                var draft = dlg.BuildShellNewDraft();
                await Task.Run(() => _mutations.CreateShellNew(draft));
                StatusText = $"已新增新建项 {draft.Extension}";
                await RefreshAsync();
                return;
            }

            if (scope.Kind == ScopeKind.SendTo)
            {
                var dlg = new AddEntryDialog(_icons, AddEntryMode.SendTo, "新增「发送到」快捷方式") { Owner = owner };
                if (dlg.ShowDialog() != true) return;
                var draft = dlg.BuildSendToDraft();
                await Task.Run(() => _mutations.CreateSendTo(draft));
                StatusText = $"已新增发送到项 {draft.DisplayName}";
                await RefreshAsync();
                return;
            }

            var verbDlg = new AddEntryDialog(_icons, AddEntryMode.RootVerb, $"新增菜单项 · {scope.DisplayName}") { Owner = owner };
            if (verbDlg.ShowDialog() != true) return;
            var verbDraft = verbDlg.BuildVerbDraft();
            var targetHive = verbDlg.TargetHive;
            var shellLoc = new RegistryLocation(
                targetHive,
                targetHive == RegistryHive.CurrentUser ? scope.HkcuShellSubKey : scope.HklmShellSubKey);

            if (!await EnsureAdminAsync(shellLoc, new PendingElevationAction
                {
                    Kind = PendingActionKinds.AddRootVerb,
                    KeyName = verbDraft.VerbName,
                    VerbDraft = verbDraft,
                })) return;

            await RunWithOptionalAclTakeoverAsync(shellLoc, takeover =>
                _mutations.CreateRootVerb(shellLoc, scope.ScopeId, verbDraft, takeover));
            StatusText = $"已新增 {verbDraft.VerbName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError($"新增失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task AddChildEntryAsync()
    {
        var parent = Inspector.Entry;
        if (parent is null || !parent.CanAddChild || parent.Location is null) return;

        var dlg = new AddEntryDialog(_icons, AddEntryMode.ChildVerb, $"在「{parent.CleanDisplayName}」下新增子项")
        {
            Owner = Application.Current?.MainWindow,
        };
        if (dlg.ShowDialog() != true) return;
        var draft = dlg.BuildVerbDraft();
        var parentLoc = parent.Location.Value.ToWritable();

        try
        {
            ClearError();
            if (!await EnsureAdminAsync(parentLoc, new PendingElevationAction
                {
                    Kind = PendingActionKinds.AddChildVerb,
                    KeyName = draft.VerbName,
                    VerbDraft = draft,
                })) return;

            await RunWithOptionalAclTakeoverAsync(parentLoc, takeover =>
                _mutations.CreateChildVerb(parentLoc, ScopeId(), draft, takeover));
            StatusText = $"已新增子项 {draft.VerbName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError($"新增子项失败：{ex.Message}");
        }
    }

    // =====================================================
    // Raw Registry Value Editor Commands
    // =====================================================

    [RelayCommand]
    private async Task SaveRawValueAsync(RawValueRowViewModel? row)
    {
        var entry = Inspector.Entry;
        if (row is null || entry?.Location is null) return;

        var writable = entry.Location.Value.ToWritable();
        try
        {
            ClearError();
            var parsed = RegistryRawValue.ParseUserValue(row.Kind, row.EditableValue);
            if (!await EnsureAdminAsync(writable, new PendingElevationAction
                {
                    Kind = PendingActionKinds.SetRawValue,
                    KeyName = entry.KeyName,
                    RawValueName = row.Name,
                    RawValueKind = row.Kind,
                    RawValueText = row.EditableValue,
                })) return;

            await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                _mutations.SetRawValue(writable, ScopeId(), entry.KeyName, row.Name, row.Kind, parsed, takeover));
            StatusText = $"已更新键值 {row.DisplayName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError($"更新键值失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task AddRawValueAsync()
    {
        var entry = Inspector.Entry;
        if (entry?.Location is null) return;

        var writable = entry.Location.Value.ToWritable();
        var name = Inspector.NewRawName.Trim();
        var kind = Inspector.NewRawKind;
        var text = Inspector.NewRawValue;
        try
        {
            ClearError();
            var parsed = RegistryRawValue.ParseUserValue(kind, text);
            if (!await EnsureAdminAsync(writable, new PendingElevationAction
                {
                    Kind = PendingActionKinds.SetRawValue,
                    KeyName = entry.KeyName,
                    RawValueName = name,
                    RawValueKind = kind,
                    RawValueText = text,
                })) return;

            await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                _mutations.SetRawValue(writable, ScopeId(), entry.KeyName, name, kind, parsed, takeover));
            Inspector.NewRawName = string.Empty;
            Inspector.NewRawValue = string.Empty;
            StatusText = $"已写入键值 {(string.IsNullOrEmpty(name) ? "(默认)" : name)}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError($"添加键值失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteRawValueAsync(RawValueRowViewModel? row)
    {
        var entry = Inspector.Entry;
        if (row is null || entry?.Location is null) return;

        if (!ConfirmDialog.Show(
            "删除注册表键值",
            $"确定删除 {entry.Location.Value.FullPath} 下的键值「{row.DisplayName}」？\n删除前会自动生成 .reg 备份。",
            confirmText: "删除", isDestructive: true)) return;

        var writable = entry.Location.Value.ToWritable();
        try
        {
            ClearError();
            if (!await EnsureAdminAsync(writable, new PendingElevationAction
                {
                    Kind = PendingActionKinds.DeleteRawValue,
                    KeyName = entry.KeyName,
                    RawValueName = row.Name,
                })) return;

            await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                _mutations.DeleteRawValue(writable, ScopeId(), entry.KeyName, row.Name, takeover));
            StatusText = $"已删除键值 {row.DisplayName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError($"删除键值失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenDllFolder() => Inspector.OpenDllFolder();

    [RelayCommand]
    private void OpenPackageFolder() => Inspector.OpenPackageFolder();

    [RelayCommand]
    private void OpenSendToFolder() => Inspector.OpenSendToFileFolder();

    [RelayCommand]
    private void OpenInRegedit() => Inspector.OpenInRegedit();

    // =====================================================
    // Scope / Extension / Drag-Drop / Pickers
    // =====================================================

    [RelayCommand]
    private void LoadCustomExtension()
    {
        var ext = (CustomExtensionInput ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(ext)) return;
        DropTarget = null;
        SwitchToExtensionScope(ext);
    }

    [RelayCommand]
    private async Task PickFileForIdentifyAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要识别右键菜单的文件",
            Filter = "所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() == true)
            await HandleDroppedPathsAsync(new[] { dlg.FileName });
    }

    [RelayCommand]
    private async Task PickFolderForIdentifyAsync()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择要识别右键菜单的文件夹",
        };
        if (dlg.ShowDialog() == true)
            await HandleDroppedPathsAsync(new[] { dlg.FolderName });
    }

    public async Task HandleDroppedPathsAsync(string[]? paths)
    {
        IsDragOver = false;
        if (paths is null || paths.Length == 0)
        {
            StatusText = "未识别拖入内容。";
            return;
        }

        var first = paths[0];
        var info = _dropAnalyzer.Analyze(first);
        switch (info.Kind)
        {
            case IdentifiedPathKind.Drive:
                DropTarget = new DropTargetContext(first, DropTargetKind.Drive, ScopeDefinition.Drive);
                SwitchToBuiltInScope(ScopeDefinition.Drive);
                break;

            case IdentifiedPathKind.Folder:
                DropTarget = new DropTargetContext(first, DropTargetKind.Folder, ScopeDefinition.Folder);
                SwitchToBuiltInScope(ScopeDefinition.Folder);
                break;

            case IdentifiedPathKind.File:
                if (string.IsNullOrEmpty(info.Extension))
                {
                    DropTarget = new DropTargetContext(first, DropTargetKind.File, ScopeDefinition.AllFiles);
                    SwitchToBuiltInScope(ScopeDefinition.AllFiles);
                }
                else
                {
                    var scope = ScopeDefinition.ForExtension(info.Extension, info.ProgId, info.PerceivedType);
                    DropTarget = new DropTargetContext(first, DropTargetKind.File, scope);
                    SwitchToExtensionScope(info.Extension);
                }
                break;

            default:
                StatusText = $"无法识别的路径：{first}";
                return;
        }

        await Task.CompletedTask;
    }

    [RelayCommand]
    private void SwitchDropFolderToBackground()
    {
        if (DropTarget is null || DropTarget.Kind != DropTargetKind.Folder) return;
        DropTarget = new DropTargetContext(DropTarget.Path, DropTargetKind.FolderBackground, ScopeDefinition.FolderBackground);
        SwitchToBuiltInScope(ScopeDefinition.FolderBackground);
    }

    [RelayCommand]
    private void SwitchDropFolderToItem()
    {
        if (DropTarget is null || DropTarget.Kind != DropTargetKind.FolderBackground) return;
        DropTarget = new DropTargetContext(DropTarget.Path, DropTargetKind.Folder, ScopeDefinition.Folder);
        SwitchToBuiltInScope(ScopeDefinition.Folder);
    }

    [RelayCommand]
    private async Task ClearDropTargetAsync()
    {
        DropTarget = null;
        if (SelectedScope is not null)
            await LoadAsync(SelectedScope.Scope);
    }

    private void SwitchToExtensionScope(string ext)
    {
        var scope = _dropAnalyzer.BuildScopeForExtension(ext);
        for (var i = Scopes.Count - 1; i >= 0; i--)
        {
            if (Scopes[i].Scope.Kind == ScopeKind.FileExtension)
                Scopes.RemoveAt(i);
        }
        var opt = new ScopeOptionViewModel(scope.DisplayName, scope);
        Scopes.Add(opt);
        SelectedScope = opt;
    }

    private void SwitchToBuiltInScope(ScopeDefinition scope)
    {
        var opt = Scopes.FirstOrDefault(s => s.Scope.Equals(scope));
        if (opt is not null)
        {
            if (ReferenceEquals(SelectedScope, opt))
                _ = LoadAsync(scope);
            else
                SelectedScope = opt;
        }
    }

    // =====================================================
    // Dialogs & System Actions
    // =====================================================

    [RelayCommand]
    private async Task ShowWin11Async()
    {
        var vm = new Win11DialogViewModel(_win11, _winVersion, _packagedScanner, _mutations, _store, _tx, EnsureAdminAsync);
        var dlg = new Win11Dialog { Owner = Application.Current?.MainWindow, DataContext = vm };
        dlg.ShowDialog();
        if (vm.AnyChanged)
        {
            NeedsExplorerRestart = true;
            RestartHintText = "Win11 菜单或屏蔽列表已更新，重启资源管理器后生效。";
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task ShowBackupsAsync()
    {
        var vm = new BackupDialogViewModel(_backup, _audit)
        {
            OnRestoreRequested = HandleRestoreAsync,
        };
        var dlg = new BackupDialog { Owner = Application.Current?.MainWindow, DataContext = vm };
        dlg.ShowDialog();
        await Task.CompletedTask;
    }

    private async Task<bool> HandleRestoreAsync(BackupEntry rec)
    {
        if (rec.Location is null)
        {
            ReportError("该备份文件里没有可识别的注册表路径，无法恢复。");
            return false;
        }

        if (!ConfirmDialog.Show(
            "恢复备份",
            $"确定将 {rec.FileName} 还原到：\n{rec.Location.Value.FullPath}\n\n还原前会自动备份当前状态，且会清除快照之后新增的子键与值。",
            confirmText: "恢复", isDestructive: true)) return false;

        var writable = rec.Location.Value.ToWritable();
        if (!await EnsureAdminAsync(writable, new PendingElevationAction
            {
                Kind = PendingActionKinds.RestoreBackup,
                KeyName = rec.KeyName,
                BackupPath = rec.FilePath,
            })) return false;

        try
        {
            ClearError();
            await RunWithOptionalAclTakeoverAsync(writable, takeover =>
                _tx.RestoreBackup(rec, ScopeId(), takeover));
            StatusText = $"已恢复备份 {rec.KeyName}";
            await RefreshAsync();
            return true;
        }
        catch (Exception ex)
        {
            ReportError($"恢复失败：{ex.Message}");
            return false;
        }
    }

    [RelayCommand]
    private async Task ShowPresetsAsync()
    {
        var vm = new PresetDialogViewModel(_presets);
        var dlg = new PresetDialog { Owner = Application.Current?.MainWindow, DataContext = vm };
        dlg.ShowDialog();
        if (vm.AppliedCount > 0 || vm.ErrorCount > 0)
        {
            _originClassifier.Invalidate();
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task RestartExplorerAsync()
    {
        if (!ConfirmDialog.Show(
            "重启资源管理器",
            "这将短暂关闭所有资源管理器窗口和任务栏，随后自动重新启动。确定继续？",
            confirmText: "重启", isDestructive: false)) return;

        StatusText = "正在重启资源管理器...";
        var (ok, err) = await ShellNotifier.RestartExplorerAsync();
        if (ok)
        {
            NeedsExplorerRestart = false;
            StatusText = "资源管理器已重启，所有更改已生效。";
        }
        else
        {
            ReportError($"重启资源管理器失败：{err}");
        }
    }

    [RelayCommand]
    private void DismissRestartBanner() => NeedsExplorerRestart = false;

    [RelayCommand]
    private void DismissError() => ErrorBanner = null;

    public void ReportError(string message) => ErrorBanner = message;
    public void ClearError() => ErrorBanner = null;

    // =====================================================
    // Elevation, ACL Takeover & Resume
    // =====================================================

    public async Task RunPendingActionAsync()
    {
        var action = _pendingStore.Peek();
        _pendingStore.Clear();
        if (action is null) return;

        var loc = new RegistryLocation(action.Hive, action.SubKey);
        if (!_tx.CanWrite(loc))
        {
            ReportError("仍未取得管理员权限，未能继续上次操作。");
            return;
        }

        try
        {
            ClearError();
            var scopeId = string.IsNullOrEmpty(action.ScopeId) ? ScopeId() : action.ScopeId;
            await RunWithOptionalAclTakeoverAsync(loc, takeover => ReplayAction(action, loc, scopeId, takeover));
            StatusText = $"已自动完成提权前操作：{action.KeyName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError($"继续上次操作失败：{ex.Message}");
        }
    }

    private void ReplayAction(PendingElevationAction a, RegistryLocation loc, string scopeId, bool takeover)
    {
        switch (a.Kind)
        {
            case PendingActionKinds.SaveVerb when a.VerbDraft is not null:
                _mutations.SaveVerbEdits(loc, scopeId, a.KeyName, a.VerbDraft, a.IncludeCommand, takeover);
                break;
            case PendingActionKinds.ToggleVerb:
                if (a.Enable) _mutations.EnableClassicVerb(loc, scopeId, a.KeyName, takeover);
                else _mutations.DisableClassicVerb(loc, scopeId, a.KeyName, takeover);
                break;
            case PendingActionKinds.DeleteVerb:
                RegistryLocation? owner = RegistryLocation.TryParse(a.SubCommandsOwnerPath, out var o) ? o : null;
                _mutations.DeleteClassicVerb(loc, scopeId, a.KeyName, a.RemoveFromSubCommandsOnly, owner, takeover);
                break;
            case PendingActionKinds.AddRootVerb when a.VerbDraft is not null:
                _mutations.CreateRootVerb(loc, scopeId, a.VerbDraft, takeover);
                break;
            case PendingActionKinds.AddChildVerb when a.VerbDraft is not null:
                _mutations.CreateChildVerb(loc, scopeId, a.VerbDraft, takeover);
                break;
            case PendingActionKinds.SetRawValue when a.RawValueText is not null:
                var val = RegistryRawValue.ParseUserValue(a.RawValueKind, a.RawValueText);
                _mutations.SetRawValue(loc, scopeId, a.KeyName, a.RawValueName ?? string.Empty, a.RawValueKind, val, takeover);
                break;
            case PendingActionKinds.DeleteRawValue:
                _mutations.DeleteRawValue(loc, scopeId, a.KeyName, a.RawValueName ?? string.Empty, takeover);
                break;
            case PendingActionKinds.ToggleShellExtPerScope:
                _mutations.ToggleShellExtensionPerScope(loc, scopeId, a.KeyName, takeover);
                break;
            case PendingActionKinds.DeleteShellExt:
                _mutations.DeleteShellExtension(loc, scopeId, a.KeyName, takeover);
                break;
            case PendingActionKinds.BlockClsid when !string.IsNullOrEmpty(a.Clsid):
                _mutations.SetClsidBlocked(a.Clsid!, true, loc.Hive, scopeId, a.KeyName, takeover);
                break;
            case PendingActionKinds.UnblockClsid when !string.IsNullOrEmpty(a.Clsid):
                _mutations.SetClsidBlocked(a.Clsid!, false, loc.Hive, scopeId, a.KeyName, takeover);
                break;
            case PendingActionKinds.Win11Toggle:
                _win11.SetModernMenuEnabled(a.Enable);
                break;
            case PendingActionKinds.SaveShellNew when a.ShellNewDraft is not null:
                _mutations.SaveShellNew(loc, a.ShellNewDraft, takeover);
                break;
            case PendingActionKinds.ToggleShellNew:
                _mutations.ToggleShellNew(loc, a.KeyName, takeover);
                break;
            case PendingActionKinds.DeleteShellNew:
                _mutations.DeleteShellNew(loc, a.KeyName, takeover);
                break;
            case PendingActionKinds.RestoreBackup when !string.IsNullOrEmpty(a.BackupPath):
                var fi = new FileInfo(a.BackupPath!);
                var rec = new BackupEntry(a.BackupPath!, fi.Name, fi.LastWriteTime, scopeId, a.KeyName, fi.Exists ? fi.Length : 0, loc);
                _tx.RestoreBackup(rec, scopeId, takeover);
                break;
        }
    }

    private async Task<bool> EnsureAdminAsync(RegistryLocation location, PendingElevationAction action)
    {
        if (_tx.CanWrite(location)) return true;

        var ok = ConfirmDialog.Show(
            "需要管理员权限",
            $"此操作需要写入系统注册表：\n{location.FullPath}\n\n是否以管理员身份重启 RCMenuManager？重启后会自动继续刚才的操作。",
            confirmText: "重启并继续",
            isDestructive: false);
        if (!ok) return false;

        action.Hive = location.WriteHive;
        action.SubKey = location.WriteSubKey;
        action.ScopeId = ScopeId();
        _pendingStore.Save(action);

        var args = $"--scope={ScopeId()} --resume";
        if (UacService.RelaunchAsAdmin(args))
            Application.Current.Shutdown();
        else
            _pendingStore.Clear();

        await Task.CompletedTask;
        return false;
    }

    private async Task RunWithOptionalAclTakeoverAsync(RegistryLocation location, Action<bool> work)
    {
        try
        {
            await Task.Run(() => work(false));
        }
        catch (Exception ex) when ((ex is UnauthorizedAccessException or System.Security.SecurityException) && IsAdministrator)
        {
            var takeover = ConfirmDialog.Show(
                "权限受限（TrustedInstaller）",
                $"注册表项受系统保护，当前管理员暂无写入权限：\n{location.FullPath}\n\n是否尝试接管所有权并授予 Administrators 完全控制后重试？\n（操作前已自动备份。）",
                confirmText: "接管并重试",
                isDestructive: true);
            if (!takeover) throw;
            await Task.Run(() => work(true));
        }
    }

    private static bool ConfirmSystemCritical(string verbName) =>
        ConfirmDialog.Show(
            "系统关键菜单项",
            $"「{verbName}」是 Windows 系统关键 verb，更改可能导致文件/文件夹无法正常打开。是否继续？",
            confirmText: "继续", isDestructive: true);

    private string ScopeId() => SelectedScope?.Scope.ScopeId ?? "AllFiles";
}
