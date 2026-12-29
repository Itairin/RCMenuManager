using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;

namespace RCMenuManager.Core.Discovery;

/// <summary>
/// Scans all "新建" (ShellNew) templates across HKCU &amp; HKLM Software\Classes,
/// including both active (<c>ShellNew</c>) and disabled (<c>-ShellNew</c>) entries.
/// </summary>
public sealed class ShellNewScanner
{
    private readonly IRegistryStore _store;

    public ShellNewScanner(IRegistryStore store)
    {
        _store = store;
    }

    public IReadOnlyList<MenuEntry> Scan()
    {
        var seenExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<MenuEntry>();

        foreach (var (hive, classesPrefix) in new[]
        {
            (RegistryHive.CurrentUser, @"Software\Classes"),
            (RegistryHive.LocalMachine, @"SOFTWARE\Classes"),
        })
        {
            foreach (var name in _store.GetSubKeyNames(hive, classesPrefix))
            {
                if (!name.StartsWith('.') || name.Length < 2) continue;
                var extKey = $@"{classesPrefix}\{name}";
                var progId = _store.GetStringValue(hive, extKey, string.Empty)
                    ?? _store.GetStringValue(RegistryHive.ClassesRoot, name, string.Empty);

                var candidate = FindShellNewKey(hive, classesPrefix, name, progId);
                if (candidate is null) continue;
                if (!seenExt.Add(name)) continue;

                var (loc, isDisabled) = candidate.Value;
                var rawValues = _store.GetAllValues(loc.Hive, loc.SubKey);
                string? GetStr(string n) =>
                    rawValues.FirstOrDefault(v => string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))?.Value as string;

                string mode;
                string value;
                if (rawValues.Any(v => string.Equals(v.Name, "NullFile", StringComparison.OrdinalIgnoreCase)))
                {
                    mode = "NullFile";
                    value = GetStr("NullFile") ?? string.Empty;
                }
                else if (rawValues.Any(v => string.Equals(v.Name, "FileName", StringComparison.OrdinalIgnoreCase)))
                {
                    mode = "FileName";
                    value = GetStr("FileName") ?? string.Empty;
                }
                else if (rawValues.Any(v => string.Equals(v.Name, "Command", StringComparison.OrdinalIgnoreCase)))
                {
                    mode = "Command";
                    value = GetStr("Command") ?? string.Empty;
                }
                else if (rawValues.Any(v => string.Equals(v.Name, "Data", StringComparison.OrdinalIgnoreCase)))
                {
                    mode = "Data";
                    value = "(二进制模板数据)";
                }
                else
                {
                    // Skip empty placeholder ShellNew keys with no creation action.
                    if (rawValues.Count == 0) continue;
                    mode = "Other";
                    value = string.Empty;
                }

                var itemName = ResolveShellNewLabel(name, progId, GetStr("ItemName"));
                var iconPath = GetStr("IconPath")
                    ?? (!string.IsNullOrEmpty(progId)
                        ? _store.GetStringValue(RegistryHive.ClassesRoot, $@"{progId}\DefaultIcon", string.Empty)
                        : null);

                results.Add(new MenuEntry
                {
                    Id = $"shellnew:{name.ToLowerInvariant()}",
                    Kind = MenuEntryKind.ShellNew,
                    DisplayName = $"{itemName} ({name})",
                    CleanDisplayName = itemName,
                    KeyName = name,
                    ShellNewType = mode,
                    ShellNewValue = value,
                    Command = mode == "Command" ? value : string.Empty,
                    FilePath = mode == "FileName" ? value : null,
                    IconExpression = string.IsNullOrWhiteSpace(iconPath) ? null : iconPath,
                    Location = loc,
                    SourceClassLabel = string.IsNullOrEmpty(progId) ? name : $"{name} ({progId})",
                    IsDisabled = isDisabled,
                    DisableReason = isDisabled ? DisableMechanism.PerScopeRenamed : DisableMechanism.None,
                    IsPerScopeDisabled = isDisabled,
                    RawValues = rawValues,
                });
            }
        }

        return results.OrderBy(r => r.IsDisabled).ThenBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private (RegistryLocation Location, bool IsDisabled)? FindShellNewKey(
        RegistryHive hive, string classesPrefix, string ext, string? progId)
    {
        var extBase = $@"{classesPrefix}\{ext}";

        // 1) Direct: .ext\ShellNew or .ext\-ShellNew
        var directActive = new RegistryLocation(hive, $@"{extBase}\ShellNew");
        if (_store.KeyExists(directActive.Hive, directActive.SubKey))
            return (directActive, false);

        var directDisabled = new RegistryLocation(hive, $@"{extBase}\-ShellNew");
        if (_store.KeyExists(directDisabled.Hive, directDisabled.SubKey))
            return (directDisabled, true);

        // 2) Nested under extension subkey: .ext\<ProgID>\ShellNew (e.g. .docx\Word.Document.12\ShellNew, .zip\CompressedFolder\ShellNew)
        foreach (var child in _store.GetSubKeyNames(hive, extBase))
        {
            if (string.Equals(child, "ShellNew", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(child, "-ShellNew", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(child, "OpenWithProgids", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(child, "PersistentHandler", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(child, "shellex", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var nestedActive = new RegistryLocation(hive, $@"{extBase}\{child}\ShellNew");
            if (_store.KeyExists(nestedActive.Hive, nestedActive.SubKey))
                return (nestedActive, false);

            var nestedDisabled = new RegistryLocation(hive, $@"{extBase}\{child}\-ShellNew");
            if (_store.KeyExists(nestedDisabled.Hive, nestedDisabled.SubKey))
                return (nestedDisabled, true);
        }

        // 3) ProgID root: <ProgID>\ShellNew or <ProgID>\-ShellNew
        if (!string.IsNullOrWhiteSpace(progId))
        {
            var progActive = new RegistryLocation(hive, $@"{classesPrefix}\{progId}\ShellNew");
            if (_store.KeyExists(progActive.Hive, progActive.SubKey))
                return (progActive, false);

            var progDisabled = new RegistryLocation(hive, $@"{classesPrefix}\{progId}\-ShellNew");
            if (_store.KeyExists(progDisabled.Hive, progDisabled.SubKey))
                return (progDisabled, true);
        }

        return null;
    }

    private string ResolveShellNewLabel(string ext, string? progId, string? itemName)
    {
        if (!string.IsNullOrWhiteSpace(itemName))
        {
            var r = MuiResourceResolver.IsIndirectReference(itemName)
                ? MuiResourceResolver.Resolve(itemName)
                : itemName;
            if (!string.IsNullOrWhiteSpace(r)) return r;
        }

        if (!string.IsNullOrWhiteSpace(progId))
        {
            var friendly = _store.GetStringValue(RegistryHive.ClassesRoot, progId, "FriendlyTypeName");
            if (!string.IsNullOrWhiteSpace(friendly))
            {
                var r = MuiResourceResolver.IsIndirectReference(friendly)
                    ? MuiResourceResolver.Resolve(friendly)
                    : friendly;
                if (!string.IsNullOrWhiteSpace(r)) return r;
            }
            var def = _store.GetStringValue(RegistryHive.ClassesRoot, progId, string.Empty);
            if (!string.IsNullOrWhiteSpace(def)) return def;
        }

        return $"{ext.TrimStart('.').ToUpperInvariant()} 文件";
    }
}
