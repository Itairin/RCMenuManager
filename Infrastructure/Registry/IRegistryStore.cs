using System;
using System.Collections.Generic;
using Microsoft.Win32;
using RCMenuManager.Domain;

namespace RCMenuManager.Infrastructure.Registry;

/// <summary>
/// Full read/write abstraction over the Windows Registry. Keeps all production
/// code, <see cref="RegFileCodec"/>, scanners, and mutations testable against an
/// in-memory store with identical semantics.
/// </summary>
public interface IRegistryStore
{
    bool KeyExists(RegistryHive hive, string subKey);
    IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey);
    IReadOnlyList<string> GetValueNames(RegistryHive hive, string subKey);
    object? GetValue(RegistryHive hive, string subKey, string name, bool expandEnvironment = false);
    RegistryValueKind GetValueKind(RegistryHive hive, string subKey, string name);
    IReadOnlyList<RegistryRawValue> GetAllValues(RegistryHive hive, string subKey);

    void CreateSubKey(RegistryHive hive, string subKey, bool allowAclTakeover = false);
    void SetValue(RegistryHive hive, string subKey, string name, object value, RegistryValueKind kind, bool allowAclTakeover = false);
    void DeleteValue(RegistryHive hive, string subKey, string name, bool allowAclTakeover = false);
    void DeleteSubKeyTree(RegistryHive hive, string subKey, bool allowAclTakeover = false);

    /// <summary>Recursively copies a subkey tree (used for per-scope rename and atomic moves).</summary>
    void CopySubKeyTree(RegistryHive srcHive, string srcSubKey, RegistryHive dstHive, string dstSubKey, bool allowAclTakeover = false);

    /// <summary>Moves a subkey tree to a new sibling/target coordinate (copy + delete).</summary>
    void MoveSubKeyTree(RegistryHive srcHive, string srcSubKey, RegistryHive dstHive, string dstSubKey, bool allowAclTakeover = false);
}

public static class RegistryStoreExtensions
{
    public static string? GetStringValue(this IRegistryStore store, RegistryHive hive, string subKey, string name)
    {
        var value = store.GetValue(hive, subKey, name, expandEnvironment: false);
        return value as string;
    }

    public static bool ValueExists(this IRegistryStore store, RegistryHive hive, string subKey, string name)
    {
        var names = store.GetValueNames(hive, subKey);
        foreach (var n in names)
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static void SetStringValue(this IRegistryStore store, RegistryHive hive, string subKey, string name, string value, bool allowAclTakeover = false) =>
        store.SetValue(hive, subKey, name, value, RegistryValueKind.String, allowAclTakeover);
}
