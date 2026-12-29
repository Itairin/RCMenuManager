using System;
using System.Collections.Generic;
using Microsoft.Win32;
using RCMenuManager.Domain;

namespace RCMenuManager.Core.Scopes;

public sealed record ScopeQueryPath(
    RegistryLocation Location,
    string SourceClassLabel,
    bool IsDisabledBranch = false);

public sealed record ScopeQueryPlan(
    IReadOnlyList<ScopeQueryPath> ShellPaths,
    IReadOnlyList<ScopeQueryPath> ShellExtPaths,
    IReadOnlyList<string> PackagedItemTypes);

/// <summary>
/// Single authoritative definition of how Windows resolves context menu entries
/// across ALL 9 scopes. Enforces two invariants:
/// <list type="number">
/// <item>ALL HKCU paths precede ALL HKLM paths (HKCU always shadows HKLM).</item>
/// <item>Inherited classes match real Explorer behavior (e.g. Desktop inherits
/// <c>Directory\Background</c>; Folder/Drive inherit <c>Folder</c> &amp;
/// <c>AllFilesystemObjects</c>; extensions walk the full 7-step chain for BOTH
/// <c>shell</c> AND <c>shellex</c>).</item>
/// </list>
/// </summary>
public static class ScopeResolver
{
    public static ScopeQueryPlan BuildPlan(ScopeDefinition scope)
    {
        var shellClasses = new List<(string ClassKey, string ShellName, string Label)>();
        var shellexClasses = new List<(string ClassKey, string Label)>();
        var packagedTypes = new List<string>();

        void AddShell(string classKey, string shellName = "shell", string? label = null) =>
            shellClasses.Add((classKey, shellName, label ?? classKey));

        void AddShellExt(string classKey, string? label = null) =>
            shellexClasses.Add((classKey, label ?? classKey));

        void AddPackaged(string itemType)
        {
            if (!packagedTypes.Contains(itemType, StringComparer.OrdinalIgnoreCase))
                packagedTypes.Add(itemType);
        }

        switch (scope.Kind)
        {
            case ScopeKind.AllFiles:
                AddShell("*");
                AddShell("AllFilesystemObjects");
                AddShellExt("*");
                AddShellExt("AllFilesystemObjects");
                AddPackaged("*");
                break;

            case ScopeKind.AllFilesystemObjects:
                AddShell("AllFilesystemObjects");
                AddShellExt("AllFilesystemObjects");
                AddPackaged("*");
                break;

            case ScopeKind.Folder:
                AddShell("Directory");
                AddShell("Folder");
                AddShell("AllFilesystemObjects");
                AddShellExt("Directory");
                AddShellExt("Folder");
                AddShellExt("AllFilesystemObjects");
                AddPackaged("Directory");
                AddPackaged("*");
                break;

            case ScopeKind.FolderBackground:
                AddShell(@"Directory\Background");
                AddShellExt(@"Directory\Background");
                AddPackaged(@"Directory\Background");
                break;

            case ScopeKind.Desktop:
                AddShell("DesktopBackground", shellName: "Shell", label: "DesktopBackground");
                // Explorer merges Directory\Background into the desktop background menu.
                AddShell(@"Directory\Background", shellName: "shell", label: @"Directory\Background");
                AddShellExt("DesktopBackground", label: "DesktopBackground");
                AddShellExt(@"Directory\Background", label: @"Directory\Background");
                AddPackaged(@"Directory\Background");
                break;

            case ScopeKind.Drive:
                AddShell("Drive");
                AddShell("Folder");
                AddShell("AllFilesystemObjects");
                AddShellExt("Drive");
                AddShellExt("Folder");
                AddShellExt("AllFilesystemObjects");
                AddPackaged("Drive");
                break;

            case ScopeKind.FileExtension when !string.IsNullOrEmpty(scope.Extension):
                var ext = scope.Extension!;
                // Full 7-step Explorer merge chain for BOTH shell and shellex:
                // 1) .ext
                AddShell(ext);
                AddShellExt(ext);
                // 2) SystemFileAssociations\.ext
                AddShell($@"SystemFileAssociations\{ext}");
                AddShellExt($@"SystemFileAssociations\{ext}");
                // 3) ProgID
                if (!string.IsNullOrEmpty(scope.ProgId))
                {
                    var progId = scope.ProgId!;
                    AddShell(progId);
                    AddShellExt(progId);
                    // 4) SystemFileAssociations\<ProgID>
                    AddShell($@"SystemFileAssociations\{progId}");
                    AddShellExt($@"SystemFileAssociations\{progId}");
                }
                // 5) SystemFileAssociations\<PerceivedType>
                if (!string.IsNullOrEmpty(scope.PerceivedType))
                {
                    var perceived = scope.PerceivedType!;
                    AddShell($@"SystemFileAssociations\{perceived}");
                    AddShellExt($@"SystemFileAssociations\{perceived}");
                }
                // 6) *
                AddShell("*");
                AddShellExt("*");
                // 7) AllFilesystemObjects
                AddShell("AllFilesystemObjects");
                AddShellExt("AllFilesystemObjects");

                AddPackaged(ext);
                AddPackaged("*");
                break;
        }

        // Expand user hive (HKCU) completely before machine hive (HKLM).
        var shellPaths = new List<ScopeQueryPath>(shellClasses.Count * 2);
        foreach (var (cls, shellName, label) in shellClasses)
            shellPaths.Add(new ScopeQueryPath(
                new RegistryLocation(RegistryHive.CurrentUser, $@"Software\Classes\{cls}\{shellName}"), label));
        foreach (var (cls, shellName, label) in shellClasses)
            shellPaths.Add(new ScopeQueryPath(
                new RegistryLocation(RegistryHive.LocalMachine, $@"SOFTWARE\Classes\{cls}\{shellName}"), label));

        var shellexPaths = new List<ScopeQueryPath>(shellexClasses.Count * 4);
        // Active & per-scope disabled branches, HKCU before HKLM.
        foreach (var (cls, label) in shellexClasses)
        {
            shellexPaths.Add(new ScopeQueryPath(
                new RegistryLocation(RegistryHive.CurrentUser, $@"Software\Classes\{cls}\shellex\ContextMenuHandlers"),
                label, IsDisabledBranch: false));
            shellexPaths.Add(new ScopeQueryPath(
                new RegistryLocation(RegistryHive.CurrentUser, $@"Software\Classes\{cls}\shellex\-ContextMenuHandlers"),
                label, IsDisabledBranch: true));
        }
        foreach (var (cls, label) in shellexClasses)
        {
            shellexPaths.Add(new ScopeQueryPath(
                new RegistryLocation(RegistryHive.LocalMachine, $@"SOFTWARE\Classes\{cls}\shellex\ContextMenuHandlers"),
                label, IsDisabledBranch: false));
            shellexPaths.Add(new ScopeQueryPath(
                new RegistryLocation(RegistryHive.LocalMachine, $@"SOFTWARE\Classes\{cls}\shellex\-ContextMenuHandlers"),
                label, IsDisabledBranch: true));
        }

        return new ScopeQueryPlan(shellPaths, shellexPaths, packagedTypes);
    }

    /// <summary>Deduplicates ShellLocations while keeping first-seen order.</summary>
    public static IReadOnlyList<ScopeQueryPath> Deduplicate(IReadOnlyList<ScopeQueryPath> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ScopeQueryPath>(paths.Count);
        foreach (var p in paths)
        {
            if (seen.Add(p.Location.NormalizeKey()))
                result.Add(p);
        }
        return result;
    }
}
