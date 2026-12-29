using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.Infrastructure.Storage;

namespace RCMenuManager.Core.Discovery;

/// <summary>
/// Classifies the provenance of any <see cref="MenuEntry"/> using strict evidence
/// (audit log creation records, preset ownership in HKCU, CommandStore, ExplorerCommandHandler,
/// COM shellex, MSIX package, Windows system binaries/resources).
/// </summary>
public sealed class EntryOriginClassifier
{
    private static readonly HashSet<string> CreationOps = new(StringComparer.OrdinalIgnoreCase)
    {
        "CreateRoot", "CreateChild", "CreateParent", "CreateShellNew",
    };

    private readonly IRegistryStore _store;
    private readonly IAuditLogStore? _auditLog;
    private readonly Func<IReadOnlyList<PresetDefinition>>? _presetProvider;

    private Lazy<HashSet<string>> _createdLocations;
    private Lazy<HashSet<string>> _presetKeys;

    public EntryOriginClassifier(
        IRegistryStore store,
        IAuditLogStore? auditLog = null,
        Func<IReadOnlyList<PresetDefinition>>? presetProvider = null)
    {
        _store = store;
        _auditLog = auditLog;
        _presetProvider = presetProvider;
        _createdLocations = new Lazy<HashSet<string>>(LoadCreatedLocations);
        _presetKeys = new Lazy<HashSet<string>>(LoadPresetKeys);
    }

    public void Invalidate()
    {
        _createdLocations = new Lazy<HashSet<string>>(LoadCreatedLocations);
        _presetKeys = new Lazy<HashSet<string>>(LoadPresetKeys);
    }

    public MenuEntryOrigin Classify(MenuEntry entry, string scopeId)
    {
        switch (entry.Kind)
        {
            case MenuEntryKind.ExplorerBuiltIn:
                return new MenuEntryOrigin(
                    MenuEntryOriginKind.ExplorerInternal,
                    "系统内建",
                    "Windows 资源管理器视图内部提供的菜单项（如查看 / 排序 / 刷新 / 属性），没有独立注册表项。",
                    entry.CanonicalVerb);

            case MenuEntryKind.PackagedCommand:
                return new MenuEntryOrigin(
                    MenuEntryOriginKind.PackagedMsix,
                    "Win11 UWP",
                    $"由 MSIX / 稀疏包 {entry.AppDisplayName ?? entry.PackageFullName} 通过 fileExplorerContextMenus 注册。可通过 HKCU 黑名单一键禁用/恢复，无需管理员权限。",
                    entry.Clsid ?? entry.ManifestPath);

            case MenuEntryKind.ShellExtension:
            {
                var isThirdParty = IsOutsideWindows(entry.DllPath);
                var scopeNote = string.IsNullOrEmpty(entry.SourceClassLabel) ? string.Empty : $"（注册位置：{entry.SourceClassLabel}）";
                return new MenuEntryOrigin(
                    MenuEntryOriginKind.ShellExtensionCom,
                    isThirdParty ? "第三方扩展" : "系统扩展",
                    $"COM 外壳扩展 DLL 处理器 {entry.Clsid}{scopeNote}。支持零提权全局屏蔽、单作用域禁启及备份后删除。",
                    entry.DllPath ?? entry.Clsid);
            }

            case MenuEntryKind.ShellNew:
                return new MenuEntryOrigin(
                    MenuEntryOriginKind.SystemBuiltIn,
                    "新建模板",
                    "注册表 ShellNew 新建菜单模板。支持启停（重命名 -ShellNew）、编辑与删除。",
                    entry.RegistryPath);

            case MenuEntryKind.SendTo:
                return new MenuEntryOrigin(
                    MenuEntryOriginKind.Application,
                    "发送到",
                    "位于当前用户 SendTo 目录的快捷方式或目标文件。支持添加、编辑、隐藏（禁用）与删除。",
                    entry.FilePath);
        }

        // Classic verb classification (strict evidence order)
        if (entry.Location is { } loc && _createdLocations.Value.Contains(loc.NormalizeKey()))
        {
            return new MenuEntryOrigin(
                MenuEntryOriginKind.ThisTool,
                "本工具",
                "由 RCMenuManager 创建（操作日志中有对应创建记录），可放心编辑或删除。",
                loc.FullPath);
        }

        if (entry.Location is { Hive: RegistryHive.CurrentUser } userLoc &&
            _presetKeys.Value.Contains(PresetKey(scopeId, entry.KeyName)))
        {
            return new MenuEntryOrigin(
                MenuEntryOriginKind.ThisTool,
                "本工具",
                "匹配本工具内置/用户推荐预设（位于当前用户 HKCU），可放心编辑或删除。",
                userLoc.FullPath);
        }

        if (entry.IsSharedCommandStore)
        {
            return new MenuEntryOrigin(
                MenuEntryOriginKind.CommandStore,
                "命令库",
                "来自系统共享命令库（CommandStore），可能被多个父菜单同时引用；删除时可选择仅从父菜单移除。",
                entry.RegistryPath);
        }

        if (!string.IsNullOrWhiteSpace(entry.ExplorerCommandHandler))
        {
            var isApp = IsOutsideWindows(entry.DllPath);
            var clsName = ResolveClsidName(entry.ExplorerCommandHandler);
            return new MenuEntryOrigin(
                MenuEntryOriginKind.ExplorerCommandHandler,
                isApp ? "应用处理器" : "系统处理器",
                $"由 ExplorerCommandHandler {entry.ExplorerCommandHandler}"
                + (string.IsNullOrEmpty(clsName) ? " 实现。" : $"（{clsName}）实现。")
                + "此类项无命令行，行为由 COM 处理器控制。",
                entry.DllPath ?? entry.ExplorerCommandHandler);
        }

        if (entry.HasDelegateExecute)
        {
            return new MenuEntryOrigin(
                MenuEntryOriginKind.ShellExtensionCom,
                "COM 代理",
                $"由 DelegateExecute COM 处理器 {entry.DelegateExecute} 执行，没有命令行。",
                entry.DelegateExecute);
        }

        if (entry.IsSystemCritical || RunsSystemBinary(entry) || LabelFromWindowsResource(entry) || IsNoCommandShellKey(entry))
        {
            return new MenuEntryOrigin(
                MenuEntryOriginKind.SystemBuiltIn,
                "系统内置",
                "Windows 自带功能（由系统资源或系统程序提供）。",
                entry.RegistryPath);
        }

        if (!string.IsNullOrWhiteSpace(entry.Command))
        {
            var exe = ExtractExeFileName(entry.ExpandedCommand.Length > 0 ? entry.ExpandedCommand : entry.Command);
            return new MenuEntryOrigin(
                MenuEntryOriginKind.Application,
                "应用注册",
                string.IsNullOrEmpty(exe)
                    ? "由应用程序写入注册表的右键菜单项。"
                    : $"由应用 {exe} 注册；删除通常不影响应用本体。",
                entry.Command);
        }

        if (entry.HasChildren)
        {
            return new MenuEntryOrigin(
                MenuEntryOriginKind.Application,
                "级联父项",
                "级联菜单父项（自身无命令，由子项提供具体操作）。",
                entry.RegistryPath);
        }

        return MenuEntryOrigin.Unknown;
    }

    private HashSet<string> LoadCreatedLocations()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_auditLog is null) return set;
        try
        {
            foreach (var rec in _auditLog.ReadAll())
            {
                if (rec.Success && CreationOps.Contains(rec.Operation) && !string.IsNullOrWhiteSpace(rec.SubKey))
                    set.Add(new RegistryLocation(rec.Hive, rec.SubKey).NormalizeKey());
            }
        }
        catch
        {
            // Unreadable audit log simply yields no creation proof.
        }
        return set;
    }

    private HashSet<string> LoadPresetKeys()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_presetProvider is null) return set;
        try
        {
            foreach (var p in _presetProvider())
            {
                if (!string.IsNullOrWhiteSpace(p.Scope) && !string.IsNullOrWhiteSpace(p.VerbName))
                    set.Add(PresetKey(p.Scope, p.VerbName));
            }
        }
        catch
        {
            // Broken catalog does not disable classification.
        }
        return set;
    }

    private static string PresetKey(string scopeId, string verbName) =>
        $"{scopeId.Trim()}|{verbName.Trim()}".ToLowerInvariant();

    private string? ResolveClsidName(string clsid)
    {
        var norm = MenuEntry.NormalizeClsid(clsid);
        if (norm is null) return null;
        var raw = _store.GetStringValue(RegistryHive.ClassesRoot, $@"CLSID\{norm}", string.Empty);
        if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith('{')) return null;
        return MuiResourceResolver.IsIndirectReference(raw) ? MuiResourceResolver.Resolve(raw) : raw;
    }

    private static bool IsNoCommandShellKey(MenuEntry e) =>
        string.IsNullOrWhiteSpace(e.Command) && !e.HasDelegateExecute && e.Children.Count == 0;

    private static bool RunsSystemBinary(MenuEntry e)
    {
        if (string.IsNullOrWhiteSpace(e.Command)) return false;
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(winDir)) return false;
        var text = e.ExpandedCommand.Length > 0 ? e.ExpandedCommand : e.Command;
        var exe = ExtractExePath(text);
        if (string.IsNullOrEmpty(exe)) return false;
        try
        {
            if (!exe.Contains('\\') && !exe.Contains('/')) return true;
            return Path.GetFullPath(exe).StartsWith(winDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool LabelFromWindowsResource(MenuEntry e)
    {
        var raw = e.MuiVerb;
        if (string.IsNullOrWhiteSpace(raw) || !MuiResourceResolver.IsIndirectReference(raw)) return false;
        var name = raw.TrimStart('@');
        var comma = name.IndexOf(',');
        if (comma > 0) name = name[..comma];
        if (name.Length == 0) return false;
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(winDir)) return false;
        try
        {
            var full = name.Contains('\\') || name.Contains(':')
                ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(name))
                : Path.Combine(winDir, "System32", name);
            return full.StartsWith(winDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsOutsideWindows(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(winDir)) return false;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(path.Trim('"'));
            if (!Path.IsPathRooted(expanded)) return false;
            return !Path.GetFullPath(expanded).StartsWith(winDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string? ExtractExePath(string command)
    {
        var t = command.Trim();
        if (t.Length == 0) return null;
        if (t.StartsWith('"'))
        {
            var end = t.IndexOf('"', 1);
            return end > 1 ? t[1..end] : null;
        }
        var space = t.IndexOf(' ');
        return space < 0 ? t : t[..space];
    }

    private static string? ExtractExeFileName(string command)
    {
        var p = ExtractExePath(command);
        if (string.IsNullOrEmpty(p)) return null;
        return p.Contains('\\') || p.Contains('/') ? Path.GetFileName(p) : p;
    }
}
