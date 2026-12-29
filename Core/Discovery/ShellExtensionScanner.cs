using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using RCMenuManager.Core.Scopes;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;

namespace RCMenuManager.Core.Discovery;

/// <summary>
/// Discovers ALL COM <c>shellex\ContextMenuHandlers</c> (active AND disabled) across
/// the full scope inheritance chain. Handles leading-space keys (<c>"      sgshellext"</c>),
/// <c>{GUID}</c>-named keys with empty default value, <c>-ContextMenuHandlers</c>,
/// <c>-{CLSID}</c> prefixes, and real HKCU/HKLM <c>Shell Extensions\Blocked</c>.
/// </summary>
public sealed class ShellExtensionScanner
{
    public const string BlockedSubKeyHkcu = @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
    public const string BlockedSubKeyHklm = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";

    private readonly IRegistryStore _store;

    public ShellExtensionScanner(IRegistryStore store)
    {
        _store = store;
    }

    public (HashSet<string> HkcuBlocked, HashSet<string> HklmBlocked) ReadBlockedClsids()
    {
        var hkcu = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hklm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in _store.GetValueNames(RegistryHive.CurrentUser, BlockedSubKeyHkcu))
        {
            var norm = MenuEntry.NormalizeClsid(name);
            if (norm is not null) hkcu.Add(norm);
        }
        foreach (var name in _store.GetValueNames(RegistryHive.LocalMachine, BlockedSubKeyHklm))
        {
            var norm = MenuEntry.NormalizeClsid(name);
            if (norm is not null) hklm.Add(norm);
        }
        return (hkcu, hklm);
    }

    public IReadOnlyList<MenuEntry> Scan(ScopeDefinition scope)
    {
        var plan = ScopeResolver.BuildPlan(scope);
        var (hkcuBlocked, hklmBlocked) = ReadBlockedClsids();

        var results = new List<MenuEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var qp in ScopeResolver.Deduplicate(plan.ShellExtPaths))
        {
            if (!_store.KeyExists(qp.Location.Hive, qp.Location.SubKey))
                continue;

            foreach (var subKeyName in _store.GetSubKeyNames(qp.Location.Hive, qp.Location.SubKey))
            {
                // Preserve exact whitespace in subKeyName!
                var handlerLoc = qp.Location.Child(subKeyName);
                var rawValues = _store.GetAllValues(handlerLoc.Hive, handlerLoc.SubKey);
                var defaultVal = _store.GetStringValue(handlerLoc.Hive, handlerLoc.SubKey, string.Empty);

                // Determine CLSID from (Default) or from the key name itself if it's a GUID.
                var hasMinusClsid = !string.IsNullOrWhiteSpace(defaultVal) && defaultVal.TrimStart().StartsWith('-');
                var clsid = MenuEntry.NormalizeClsid(defaultVal) ?? MenuEntry.NormalizeClsid(subKeyName);
                if (clsid is null) continue;

                // Deduplicate by (sourceClass, clsid) or (subKeyName, clsid) so HKCU shadows HKLM.
                var dedupKey = $"{qp.SourceClassLabel}|{clsid}";
                if (!seen.Add(dedupKey)) continue;

                var (friendlyName, dllPath) = ResolveClsidInfo(clsid);
                var fileDesc = ReadDllDescription(dllPath);
                var knownLabel = MenuTextNormalizer.ResolveKnownClsid(clsid);

                var trimmedKey = subKeyName.Trim();
                var displayName = !string.IsNullOrEmpty(knownLabel)
                    ? knownLabel
                    : !string.IsNullOrEmpty(friendlyName)
                        ? friendlyName
                        : !string.IsNullOrEmpty(fileDesc)
                            ? fileDesc
                            : !string.IsNullOrEmpty(trimmedKey) && !trimmedKey.StartsWith('{')
                                ? trimmedKey
                                : clsid;

                var isBlockedHkcu = hkcuBlocked.Contains(clsid);
                var isBlockedHklm = hklmBlocked.Contains(clsid);
                var isPerScopeDisabled = qp.IsDisabledBranch || hasMinusClsid;
                var isDisabled = isBlockedHkcu || isBlockedHklm || isPerScopeDisabled;

                var disableReason = isBlockedHkcu
                    ? DisableMechanism.BlockedClsidHkcu
                    : isBlockedHklm
                        ? DisableMechanism.BlockedClsidHklm
                        : isPerScopeDisabled
                            ? DisableMechanism.PerScopeRenamed
                            : DisableMechanism.None;

                results.Add(new MenuEntry
                {
                    Id = $"shellex:{handlerLoc.NormalizeKey()}",
                    Kind = MenuEntryKind.ShellExtension,
                    DisplayName = displayName,
                    CleanDisplayName = MenuTextNormalizer.StripAccessKeys(displayName),
                    KeyName = subKeyName,
                    Clsid = clsid,
                    DllPath = string.IsNullOrEmpty(dllPath) ? null : dllPath,
                    HandlerFriendlyName = !string.IsNullOrEmpty(friendlyName) ? friendlyName : fileDesc,
                    Location = handlerLoc,
                    SourceClassLabel = qp.SourceClassLabel,
                    IsDisabled = isDisabled,
                    DisableReason = disableReason,
                    IsBlockedGlobally = isBlockedHkcu || isBlockedHklm,
                    IsBlockedInHkcu = isBlockedHkcu,
                    IsBlockedInHklm = isBlockedHklm,
                    IsPerScopeDisabled = isPerScopeDisabled,
                    IconExpression = !string.IsNullOrEmpty(dllPath) ? $"{dllPath},0" : null,
                    RawValues = rawValues,
                });
            }
        }

        return results;
    }

    public (string FriendlyName, string DllPath) ResolveClsidInfo(string clsid)
    {
        var norm = MenuEntry.NormalizeClsid(clsid);
        if (norm is null) return (string.Empty, string.Empty);

        var name = _store.GetStringValue(RegistryHive.ClassesRoot, $@"CLSID\{norm}", string.Empty) ?? string.Empty;
        if (name.StartsWith('{')) name = string.Empty;

        var dll = _store.GetStringValue(RegistryHive.ClassesRoot, $@"CLSID\{norm}\InprocServer32", string.Empty)
            ?? _store.GetStringValue(RegistryHive.ClassesRoot, $@"CLSID\{norm}\LocalServer32", string.Empty)
            ?? string.Empty;

        return (name.Trim(), dll.Trim('"').Trim());
    }

    public static string? ReadDllDescription(string? dllPath)
    {
        if (string.IsNullOrWhiteSpace(dllPath)) return null;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(dllPath.Trim('"'));
            if (!File.Exists(expanded)) return null;
            var info = FileVersionInfo.GetVersionInfo(expanded);
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
            if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
            return null;
        }
        catch
        {
            return null;
        }
    }
}
