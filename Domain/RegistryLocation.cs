using System;
using Microsoft.Win32;

namespace RCMenuManager.Domain;

/// <summary>
/// Strongly-typed registry coordinate (hive + subkey path). Single authoritative
/// parser and formatter across the entire application — replaces four duplicate
/// string-splitting helpers that used to disagree on HKCR and short/long hive names.
/// </summary>
public readonly record struct RegistryLocation(RegistryHive Hive, string SubKey)
{
    /// <summary>Short hive prefix used in UI and logs, e.g. <c>HKCU\Software\...</c>.</summary>
    public string FullPath => $"{ShortHiveName(Hive)}\\{SubKey}";

    /// <summary>Full hive name used in Windows Registry Editor v5.00 (.reg) files.</summary>
    public string FullLongPath => $"{LongHiveName(Hive)}\\{SubKey}";

    /// <summary>
    /// Normalized hive for write operations. HKCR is a merged virtual view; writing
    /// machine-wide entries targets HKLM\SOFTWARE\Classes.
    /// </summary>
    public RegistryHive WriteHive => Hive == RegistryHive.ClassesRoot
        ? RegistryHive.LocalMachine
        : Hive;

    /// <summary>
    /// Normalized subkey for write operations. Preserves exact leading/trailing spaces
    /// in subkey segments (critical for keys such as <c>"      sgshellext"</c>) and
    /// prepends <c>SOFTWARE\Classes\</c> when mapping from HKCR.
    /// </summary>
    public string WriteSubKey
    {
        get
        {
            if (Hive == RegistryHive.ClassesRoot &&
                !SubKey.StartsWith(@"SOFTWARE\Classes\", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(SubKey, @"SOFTWARE\Classes", StringComparison.OrdinalIgnoreCase))
            {
                return string.IsNullOrEmpty(SubKey)
                    ? @"SOFTWARE\Classes"
                    : @"SOFTWARE\Classes\" + SubKey;
            }
            return SubKey;
        }
    }

    /// <summary>Returns the canonical writable coordinate (HKCR normalized to HKLM\SOFTWARE\Classes).</summary>
    public RegistryLocation ToWritable() => new(WriteHive, WriteSubKey);

    /// <summary>Canonical lower-cased key for case-insensitive identity comparison.</summary>
    public string NormalizeKey() => $"{ShortHiveName(Hive)}|{SubKey}".ToLowerInvariant();

    /// <summary>Returns a child subkey coordinate without altering whitespace inside <paramref name="childName"/>.</summary>
    public RegistryLocation Child(string childName) =>
        string.IsNullOrEmpty(SubKey)
            ? new RegistryLocation(Hive, childName)
            : new RegistryLocation(Hive, $"{SubKey}\\{childName}");

    /// <summary>Parent key coordinate, or null if at the hive root.</summary>
    public RegistryLocation? Parent
    {
        get
        {
            var idx = SubKey.LastIndexOf('\\');
            return idx <= 0 ? null : new RegistryLocation(Hive, SubKey[..idx]);
        }
    }

    /// <summary>Leaf key name (exact casing and whitespace preserved).</summary>
    public string LeafName
    {
        get
        {
            var idx = SubKey.LastIndexOf('\\');
            return idx < 0 ? SubKey : SubKey[(idx + 1)..];
        }
    }

    public override string ToString() => FullPath;

    public static string ShortHiveName(RegistryHive hive) => hive switch
    {
        RegistryHive.CurrentUser => "HKCU",
        RegistryHive.LocalMachine => "HKLM",
        RegistryHive.ClassesRoot => "HKCR",
        RegistryHive.Users => "HKU",
        RegistryHive.CurrentConfig => "HKCC",
        _ => hive.ToString(),
    };

    public static string LongHiveName(RegistryHive hive) => hive switch
    {
        RegistryHive.CurrentUser => "HKEY_CURRENT_USER",
        RegistryHive.LocalMachine => "HKEY_LOCAL_MACHINE",
        RegistryHive.ClassesRoot => "HKEY_CLASSES_ROOT",
        RegistryHive.Users => "HKEY_USERS",
        RegistryHive.CurrentConfig => "HKEY_CURRENT_CONFIG",
        _ => hive.ToString(),
    };

    /// <summary>
    /// Parses a registry path with either short (HKCU/HKLM/HKCR/HKU/HKCC) or long
    /// (HKEY_CURRENT_USER/...) hive names. Never silently falls back to HKCU for an
    /// unknown hive prefix.
    /// </summary>
    public static bool TryParse(string? path, out RegistryLocation location)
    {
        location = default;
        if (string.IsNullOrWhiteSpace(path)) return false;

        var raw = path.Trim();
        var sep = raw.IndexOf('\\');
        var hiveToken = (sep < 0 ? raw : raw[..sep]).ToUpperInvariant();
        var subKey = sep < 0 ? string.Empty : raw[(sep + 1)..];

        RegistryHive? hive = hiveToken switch
        {
            "HKCU" or "HKEY_CURRENT_USER" or "CURRENTUSER" => RegistryHive.CurrentUser,
            "HKLM" or "HKEY_LOCAL_MACHINE" or "LOCALMACHINE" => RegistryHive.LocalMachine,
            "HKCR" or "HKEY_CLASSES_ROOT" or "CLASSESROOT" => RegistryHive.ClassesRoot,
            "HKU" or "HKEY_USERS" or "USERS" => RegistryHive.Users,
            "HKCC" or "HKEY_CURRENT_CONFIG" or "CURRENTCONFIG" => RegistryHive.CurrentConfig,
            _ => null,
        };

        if (hive is null) return false;
        location = new RegistryLocation(hive.Value, subKey);
        return true;
    }

    public static RegistryLocation Parse(string path) =>
        TryParse(path, out var loc)
            ? loc
            : throw new FormatException($"无法识别的注册表路径：{path}");
}
