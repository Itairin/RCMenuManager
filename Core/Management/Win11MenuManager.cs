using System;
using System.Collections.Generic;
using Microsoft.Win32;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;

namespace RCMenuManager.Core.Management;

/// <summary>
/// Manages Win11 modern/classic menu switch AND the **REAL** Windows
/// <c>Shell Extensions\Blocked</c> list across BOTH HKCU and HKLM
/// (fixes the legacy bug that read/wrote the non-existent <c>Shell\Block</c> key).
/// </summary>
public sealed class Win11MenuManager
{
    public const string ClassicOverrideRoot = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    public const string InprocKey = ClassicOverrideRoot + @"\InprocServer32";

    private readonly IRegistryStore _store;
    private readonly WriteTransactionService _tx;
    private readonly ShellExtensionScanner _shellex;
    private readonly PackagedAppScanner _packaged;
    private readonly MenuMutationService _mutations;

    public Win11MenuManager(
        IRegistryStore store,
        WriteTransactionService tx,
        ShellExtensionScanner shellex,
        PackagedAppScanner packaged,
        MenuMutationService mutations)
    {
        _store = store;
        _tx = tx;
        _shellex = shellex;
        _packaged = packaged;
        _mutations = mutations;
    }

    public bool IsClassicMenuForced => _store.KeyExists(RegistryHive.CurrentUser, ClassicOverrideRoot);

    public bool IsModernMenuEnabled => !IsClassicMenuForced;

    public void SetModernMenuEnabled(bool enableModern)
    {
        var loc = new RegistryLocation(RegistryHive.CurrentUser, ClassicOverrideRoot);
        if (enableModern && IsClassicMenuForced)
        {
            _tx.Execute(loc, "Win11", "Win11Menu", "EnableModernMenu",
                (s, target) => s.DeleteSubKeyTree(target.Hive, target.SubKey));
        }
        else if (!enableModern && !IsClassicMenuForced)
        {
            var inprocLoc = new RegistryLocation(RegistryHive.CurrentUser, InprocKey);
            _tx.Execute(inprocLoc, "Win11", "Win11Menu", "ForceClassicMenu", (s, target) =>
            {
                s.CreateSubKey(target.Hive, target.SubKey);
                s.SetStringValue(target.Hive, target.SubKey, string.Empty, string.Empty);
            });
        }
    }

    public IReadOnlyList<BlockedExtensionEntry> GetBlockedList()
    {
        var list = new List<BlockedExtensionEntry>();
        AppendFrom(list, RegistryHive.CurrentUser, ShellExtensionScanner.BlockedSubKeyHkcu);
        AppendFrom(list, RegistryHive.LocalMachine, ShellExtensionScanner.BlockedSubKeyHklm);
        return list;
    }

    public void BlockClsid(string clsid, string? reason = null, RegistryHive hive = RegistryHive.CurrentUser, bool allowAclTakeover = false) =>
        _mutations.SetClsidBlocked(clsid, blocked: true, hive: hive, scopeId: "Win11", friendlyName: reason, allowAclTakeover: allowAclTakeover);

    public void UnblockClsid(string clsid, RegistryHive hive, bool allowAclTakeover = false) =>
        _mutations.SetClsidBlocked(clsid, blocked: false, hive: hive, scopeId: "Win11", allowAclTakeover: allowAclTakeover);

    private void AppendFrom(List<BlockedExtensionEntry> target, RegistryHive hive, string subKey)
    {
        foreach (var rawVal in _store.GetAllValues(hive, subKey))
        {
            var norm = MenuEntry.NormalizeClsid(rawVal.Name);
            if (norm is null) continue;

            var reason = rawVal.Value as string ?? string.Empty;
            var (friendly, dll) = _shellex.ResolveClsidInfo(norm);
            var pkg = _packaged.FindPackageNameForClsid(norm);
            var known = MenuTextNormalizer.ResolveKnownClsid(norm);
            var display = !string.IsNullOrEmpty(known)
                ? known
                : !string.IsNullOrEmpty(friendly)
                    ? friendly
                    : !string.IsNullOrEmpty(reason)
                        ? reason
                        : !string.IsNullOrEmpty(pkg)
                            ? pkg
                            : norm;

            target.Add(new BlockedExtensionEntry(norm, hive, display, dll, pkg, reason));
        }
    }
}
