using System;
using System.Collections.Generic;
using System.Security;
using Microsoft.Win32;
using RCMenuManager.Domain;

namespace RCMenuManager.Infrastructure.Registry;

/// <summary>
/// Production <see cref="IRegistryStore"/> backed by <see cref="RegistryKey.OpenBaseKey"/>
/// with optional TrustedInstaller ACL takeover when elevated.
/// </summary>
public sealed class Win32RegistryStore : IRegistryStore
{
    private readonly Func<bool> _isAdmin;

    public Win32RegistryStore(Func<bool>? isAdmin = null)
    {
        _isAdmin = isAdmin ?? (() => false);
    }

    public bool KeyExists(RegistryHive hive, string subKey)
    {
        try
        {
            using var root = OpenBase(hive);
            using var key = root.OpenSubKey(subKey, writable: false);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<string> GetSubKeyNames(RegistryHive hive, string subKey)
    {
        try
        {
            using var root = OpenBase(hive);
            using var key = string.IsNullOrEmpty(subKey) ? root : root.OpenSubKey(subKey, writable: false);
            return key?.GetSubKeyNames() ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public IReadOnlyList<string> GetValueNames(RegistryHive hive, string subKey)
    {
        try
        {
            using var root = OpenBase(hive);
            using var key = root.OpenSubKey(subKey, writable: false);
            return key?.GetValueNames() ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public object? GetValue(RegistryHive hive, string subKey, string name, bool expandEnvironment = false)
    {
        try
        {
            using var root = OpenBase(hive);
            using var key = root.OpenSubKey(subKey, writable: false);
            if (key is null) return null;
            var options = expandEnvironment
                ? RegistryValueOptions.None
                : RegistryValueOptions.DoNotExpandEnvironmentNames;
            return key.GetValue(name, null, options);
        }
        catch
        {
            return null;
        }
    }

    public RegistryValueKind GetValueKind(RegistryHive hive, string subKey, string name)
    {
        try
        {
            using var root = OpenBase(hive);
            using var key = root.OpenSubKey(subKey, writable: false);
            return key?.GetValueKind(name) ?? RegistryValueKind.Unknown;
        }
        catch
        {
            return RegistryValueKind.Unknown;
        }
    }

    public IReadOnlyList<RegistryRawValue> GetAllValues(RegistryHive hive, string subKey)
    {
        try
        {
            using var root = OpenBase(hive);
            using var key = root.OpenSubKey(subKey, writable: false);
            if (key is null) return Array.Empty<RegistryRawValue>();

            var names = key.GetValueNames();
            var list = new List<RegistryRawValue>(names.Length);
            foreach (var name in names)
            {
                try
                {
                    var kind = key.GetValueKind(name);
                    var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    list.Add(new RegistryRawValue(name, kind, value));
                }
                catch
                {
                    // Skip unreadable individual value without aborting the key.
                }
            }
            // Keep "(默认)" first, then alphabetical order.
            list.Sort((a, b) =>
            {
                if (a.IsDefault != b.IsDefault) return a.IsDefault ? -1 : 1;
                return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            });
            return list;
        }
        catch
        {
            return Array.Empty<RegistryRawValue>();
        }
    }

    public void CreateSubKey(RegistryHive hive, string subKey, bool allowAclTakeover = false) =>
        WithAclRetry(hive, subKey, recursive: false, allowAclTakeover, () =>
        {
            using var root = OpenBase(hive);
            using var key = root.CreateSubKey(subKey, writable: true);
            if (key is null)
                throw new InvalidOperationException($"无法创建注册表项：{RegistryLocation.ShortHiveName(hive)}\\{subKey}");
        });

    public void SetValue(RegistryHive hive, string subKey, string name, object value, RegistryValueKind kind, bool allowAclTakeover = false) =>
        WithAclRetry(hive, subKey, recursive: false, allowAclTakeover, () =>
        {
            using var root = OpenBase(hive);
            using var key = root.CreateSubKey(subKey, writable: true);
            if (key is null)
                throw new InvalidOperationException($"无法打开或创建注册表项：{RegistryLocation.ShortHiveName(hive)}\\{subKey}");
            key.SetValue(name, value, kind);
        });

    public void DeleteValue(RegistryHive hive, string subKey, string name, bool allowAclTakeover = false) =>
        WithAclRetry(hive, subKey, recursive: false, allowAclTakeover, () =>
        {
            using var root = OpenBase(hive);
            using var key = root.OpenSubKey(subKey, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        });

    public void DeleteSubKeyTree(RegistryHive hive, string subKey, bool allowAclTakeover = false) =>
        WithAclRetry(hive, subKey, recursive: true, allowAclTakeover, () =>
        {
            using var root = OpenBase(hive);
            root.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        });

    public void CopySubKeyTree(RegistryHive srcHive, string srcSubKey, RegistryHive dstHive, string dstSubKey, bool allowAclTakeover = false)
    {
        if (!KeyExists(srcHive, srcSubKey))
            throw new InvalidOperationException($"源注册表项不存在：{RegistryLocation.ShortHiveName(srcHive)}\\{srcSubKey}");

        CreateSubKey(dstHive, dstSubKey, allowAclTakeover);
        foreach (var raw in GetAllValues(srcHive, srcSubKey))
        {
            if (raw.Value is not null)
                SetValue(dstHive, dstSubKey, raw.Name, raw.Value, raw.Kind, allowAclTakeover);
        }
        foreach (var child in GetSubKeyNames(srcHive, srcSubKey))
        {
            CopySubKeyTree(
                srcHive,
                string.IsNullOrEmpty(srcSubKey) ? child : $"{srcSubKey}\\{child}",
                dstHive,
                string.IsNullOrEmpty(dstSubKey) ? child : $"{dstSubKey}\\{child}",
                allowAclTakeover);
        }
    }

    public void MoveSubKeyTree(RegistryHive srcHive, string srcSubKey, RegistryHive dstHive, string dstSubKey, bool allowAclTakeover = false)
    {
        CopySubKeyTree(srcHive, srcSubKey, dstHive, dstSubKey, allowAclTakeover);
        DeleteSubKeyTree(srcHive, srcSubKey, allowAclTakeover);
    }

    private void WithAclRetry(RegistryHive hive, string subKey, bool recursive, bool allowAclTakeover, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            if (!allowAclTakeover || !_isAdmin())
                throw;
            // For CreateSubKey on a locked parent, also attempt parent takeover.
            var granted = RegistryAclHelper.TryGrantAdministratorsFullControl(hive, subKey, recursive);
            if (!granted)
            {
                var loc = new RegistryLocation(hive, subKey);
                if (loc.Parent is { } parent)
                    granted = RegistryAclHelper.TryGrantAdministratorsFullControl(parent.Hive, parent.SubKey, recursive: false);
            }
            if (!granted)
                throw;
            action();
        }
    }

    private static RegistryKey OpenBase(RegistryHive hive) =>
        RegistryKey.OpenBaseKey(hive, RegistryView.Default);
}
