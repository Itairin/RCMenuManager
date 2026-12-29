using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;

namespace RCMenuManager.Tests;

/// <summary>
/// Strict in-memory <see cref="IRegistryStore"/> simulating HKCU, HKLM, and the
/// merged HKCR virtual view (HKCU\Software\Classes overrides HKLM\SOFTWARE\Classes).
/// Preserves exact whitespace in subkey names (e.g. "      sgshellext").
/// </summary>
public sealed class InMemoryRegistryStore : IRegistryStore
{
    private sealed class KeyNode
    {
        public Dictionary<string, (object Value, RegistryValueKind Kind)> Values { get; } =
            new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, KeyNode> Children { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<RegistryHive, KeyNode> _roots = new()
    {
        [RegistryHive.CurrentUser] = new KeyNode(),
        [RegistryHive.LocalMachine] = new KeyNode(),
        [RegistryHive.ClassesRoot] = new KeyNode(),
        [RegistryHive.Users] = new KeyNode(),
        [RegistryHive.CurrentConfig] = new KeyNode(),
    };

    public bool KeyExists(RegistryHive hive, string subKey)
    {
        if (hive == RegistryHive.ClassesRoot)
        {
            return FindNode(RegistryHive.CurrentUser, @"Software\Classes\" + subKey) is not null
                || FindNode(RegistryHive.LocalMachine, @"SOFTWARE\Classes\" + subKey) is not null
                || FindNode(RegistryHive.ClassesRoot, subKey) is not null;
        }
        return FindNode(hive, subKey) is not null;
    }

    public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey)
    {
        if (hive == RegistryHive.ClassesRoot)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in GetSubKeyNames(RegistryHive.CurrentUser, @"Software\Classes\" + subKey)) set.Add(n);
            foreach (var n in GetSubKeyNames(RegistryHive.LocalMachine, @"SOFTWARE\Classes\" + subKey)) set.Add(n);
            var direct = FindNode(RegistryHive.ClassesRoot, subKey);
            if (direct is not null) foreach (var n in direct.Children.Keys) set.Add(n);
            return set.ToList();
        }

        var node = FindNode(hive, subKey);
        return node?.Children.Keys.ToList() ?? new List<string>();
    }

    public IReadOnlyList<string> GetValueNames(RegistryHive hive, string subKey)
    {
        var node = ResolveReadNode(hive, subKey);
        return node?.Values.Keys.ToList() ?? new List<string>();
    }

    public object? GetValue(RegistryHive hive, string subKey, string name, bool expandEnvironment = false)
    {
        if (hive == RegistryHive.ClassesRoot)
        {
            var v = GetValue(RegistryHive.CurrentUser, @"Software\Classes\" + subKey, name, expandEnvironment)
                ?? GetValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\" + subKey, name, expandEnvironment)
                ?? (FindNode(RegistryHive.ClassesRoot, subKey)?.Values.TryGetValue(name, out var direct) == true ? direct.Value : null);
            return v;
        }

        var node = FindNode(hive, subKey);
        if (node is null || !node.Values.TryGetValue(name, out var entry)) return null;
        if (expandEnvironment && entry.Kind == RegistryValueKind.ExpandString && entry.Value is string s)
            return Environment.ExpandEnvironmentVariables(s);
        return entry.Value;
    }

    public RegistryValueKind GetValueKind(RegistryHive hive, string subKey, string name)
    {
        var node = ResolveReadNode(hive, subKey);
        return node is not null && node.Values.TryGetValue(name, out var entry)
            ? entry.Kind
            : RegistryValueKind.Unknown;
    }

    public IReadOnlyList<RegistryRawValue> GetAllValues(RegistryHive hive, string subKey)
    {
        var node = ResolveReadNode(hive, subKey);
        if (node is null) return Array.Empty<RegistryRawValue>();
        return node.Values
            .Select(kv => new RegistryRawValue(kv.Key, kv.Value.Kind, kv.Value.Value))
            .OrderBy(r => r.IsDefault ? 0 : 1)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void CreateSubKey(RegistryHive hive, string subKey, bool allowAclTakeover = false)
    {
        GetOrCreateNode(hive, subKey);
    }

    public void SetValue(RegistryHive hive, string subKey, string name, object value, RegistryValueKind kind, bool allowAclTakeover = false)
    {
        var node = GetOrCreateNode(hive, subKey);
        node.Values[name] = (value, kind);
    }

    public void DeleteValue(RegistryHive hive, string subKey, string name, bool allowAclTakeover = false)
    {
        var node = FindNode(hive, subKey);
        node?.Values.Remove(name);
    }

    public void DeleteSubKeyTree(RegistryHive hive, string subKey, bool allowAclTakeover = false)
    {
        var parts = SplitKey(subKey);
        if (parts.Length == 0)
        {
            _roots[hive] = new KeyNode();
            return;
        }

        var parent = _roots[hive];
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (!parent.Children.TryGetValue(parts[i], out var next)) return;
            parent = next;
        }
        parent.Children.Remove(parts[^1]);
    }

    public void CopySubKeyTree(RegistryHive srcHive, string srcSubKey, RegistryHive dstHive, string dstSubKey, bool allowAclTakeover = false)
    {
        var src = FindNode(srcHive, srcSubKey)
            ?? throw new InvalidOperationException($"Source key missing: {srcHive}\\{srcSubKey}");
        var dst = GetOrCreateNode(dstHive, dstSubKey);
        CopyRecursive(src, dst);
    }

    public void MoveSubKeyTree(RegistryHive srcHive, string srcSubKey, RegistryHive dstHive, string dstSubKey, bool allowAclTakeover = false)
    {
        CopySubKeyTree(srcHive, srcSubKey, dstHive, dstSubKey, allowAclTakeover);
        DeleteSubKeyTree(srcHive, srcSubKey, allowAclTakeover);
    }

    private static void CopyRecursive(KeyNode src, KeyNode dst)
    {
        dst.Values.Clear();
        dst.Children.Clear();
        foreach (var (k, v) in src.Values) dst.Values[k] = v;
        foreach (var (name, child) in src.Children)
        {
            var copy = new KeyNode();
            CopyRecursive(child, copy);
            dst.Children[name] = copy;
        }
    }

    private KeyNode? ResolveReadNode(RegistryHive hive, string subKey)
    {
        if (hive == RegistryHive.ClassesRoot)
        {
            return FindNode(RegistryHive.CurrentUser, @"Software\Classes\" + subKey)
                ?? FindNode(RegistryHive.LocalMachine, @"SOFTWARE\Classes\" + subKey)
                ?? FindNode(RegistryHive.ClassesRoot, subKey);
        }
        return FindNode(hive, subKey);
    }

    private KeyNode? FindNode(RegistryHive hive, string subKey)
    {
        if (!_roots.TryGetValue(hive, out var cur)) return null;
        foreach (var part in SplitKey(subKey))
        {
            if (!cur.Children.TryGetValue(part, out var next)) return null;
            cur = next;
        }
        return cur;
    }

    private KeyNode GetOrCreateNode(RegistryHive hive, string subKey)
    {
        var cur = _roots[hive];
        foreach (var part in SplitKey(subKey))
        {
            if (!cur.Children.TryGetValue(part, out var next))
            {
                next = new KeyNode();
                cur.Children[part] = next;
            }
            cur = next;
        }
        return cur;
    }

    private static string[] SplitKey(string subKey) =>
        string.IsNullOrEmpty(subKey)
            ? Array.Empty<string>()
            : subKey.Split('\\', StringSplitOptions.RemoveEmptyEntries);
}
