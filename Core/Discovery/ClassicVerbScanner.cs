using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;
using RCMenuManager.Core.Scopes;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;

namespace RCMenuManager.Core.Discovery;

/// <summary>
/// Scans classic registry verb trees across a <see cref="ScopeQueryPlan"/>.
/// Tracks shadowed copies across hives/classes, detects ALL stubborn hidden
/// mechanisms (LegacyDisable, ProgrammaticAccessOnly, HideBasedOnVelocityId),
/// preserves exact RegistryLocation on every cascading child, and attaches all
/// actual raw registry values.
/// </summary>
public sealed class ClassicVerbScanner
{
    private readonly IRegistryStore _store;

    public ClassicVerbScanner(IRegistryStore store)
    {
        _store = store;
    }

    public IReadOnlyList<MenuEntry> Scan(ScopeDefinition scope)
    {
        var plan = ScopeResolver.BuildPlan(scope);
        var paths = ScopeResolver.Deduplicate(plan.ShellPaths);

        var winners = new Dictionary<string, (MenuEntry Entry, List<RegistryLocation> Shadowed)>(StringComparer.OrdinalIgnoreCase);
        var orderedKeys = new List<string>();

        foreach (var qp in paths)
        {
            if (!_store.KeyExists(qp.Location.Hive, qp.Location.SubKey))
                continue;

            foreach (var verbName in _store.GetSubKeyNames(qp.Location.Hive, qp.Location.SubKey))
            {
                var verbLoc = qp.Location.Child(verbName);
                if (winners.TryGetValue(verbName, out var existing))
                {
                    // Record the shadowed copy so the user understands why deleting HKCU
                    // might reveal an underlying HKLM/inherited entry.
                    existing.Shadowed.Add(verbLoc);
                    continue;
                }

                var entry = ParseVerb(verbLoc, verbName, qp.SourceClassLabel, depth: 0, isSharedCommandStore: false, subCommandsOwner: null);
                winners[verbName] = (entry, new List<RegistryLocation>());
                orderedKeys.Add(verbName);
            }
        }

        var result = new List<MenuEntry>(orderedKeys.Count);
        foreach (var key in orderedKeys)
        {
            var (entry, shadowed) = winners[key];
            if (shadowed.Count > 0)
            {
                result.Add(CloneWithShadowed(entry, shadowed));
            }
            else
            {
                result.Add(entry);
            }
        }

        return SortByPosition(result);
    }

    public RegistryLocation? FindVerbInScope(ScopeDefinition scope, string verbName)
    {
        if (string.IsNullOrWhiteSpace(verbName)) return null;
        var plan = ScopeResolver.BuildPlan(scope);
        foreach (var qp in ScopeResolver.Deduplicate(plan.ShellPaths))
        {
            var verbLoc = qp.Location.Child(verbName);
            if (_store.KeyExists(verbLoc.Hive, verbLoc.SubKey))
                return verbLoc;
        }
        return null;
    }

    private MenuEntry ParseVerb(
        RegistryLocation verbLoc,
        string verbName,
        string sourceClassLabel,
        int depth,
        bool isSharedCommandStore,
        RegistryLocation? subCommandsOwner)
    {
        var rawValues = _store.GetAllValues(verbLoc.Hive, verbLoc.SubKey);
        string? GetStr(string name) =>
            rawValues.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))?.Value as string;
        bool HasVal(string name) =>
            rawValues.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
        uint? GetDWord(string name)
        {
            var v = rawValues.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;
            return v switch
            {
                int i => unchecked((uint)i),
                uint u => u,
                _ => null,
            };
        }

        var defaultName = GetStr(string.Empty);
        var muiVerb = GetStr("MUIVerb");
        var icon = GetStr("Icon");
        var position = GetStr("Position");
        var delegateExecute = GetStr("DelegateExecute");
        var explorerCommandHandler = GetStr("ExplorerCommandHandler");
        var appliesTo = GetStr("AppliesTo");

        var hasExtended = HasVal("Extended");
        var hasProgrammatic = HasVal("ProgrammaticAccessOnly");
        var hasLegacyDisable = HasVal("LegacyDisable");
        var hasNeverDefault = HasVal("NeverDefault");
        var hasLuaShield = HasVal("HasLUAShield");
        var hasSepBefore = HasVal("SeparatorBefore");
        var hasSepAfter = HasVal("SeparatorAfter");

        var hideVel = GetDWord("HideBasedOnVelocityId");
        var showVel = GetDWord("ShowBasedOnVelocityId");
        var hasVelocity = hideVel.HasValue || showVel.HasValue;
        // Stubborn Win10/11 hidden verbs (cmd, 123pan, etc.) use HideBasedOnVelocityId
        // without a matching ShowBasedOnVelocityId.
        var isVelocityHidden = hideVel.HasValue && !showVel.HasValue;

        var isDisabled = hasProgrammatic || hasLegacyDisable || isVelocityHidden;
        var disableReason = hasProgrammatic
            ? DisableMechanism.ProgrammaticAccessOnly
            : hasLegacyDisable
                ? DisableMechanism.LegacyDisable
                : isVelocityHidden
                    ? DisableMechanism.VelocityHidden
                    : DisableMechanism.None;

        var hasNoStoredLabel = string.IsNullOrWhiteSpace(defaultName) && string.IsNullOrWhiteSpace(muiVerb);
        var displayName = ResolveDisplayName(muiVerb, defaultName, verbName, explorerCommandHandler);
        var cleanName = MenuTextNormalizer.StripAccessKeys(displayName);

        var cmdLoc = verbLoc.Child("command");
        var command = _store.GetStringValue(cmdLoc.Hive, cmdLoc.SubKey, string.Empty) ?? string.Empty;
        var expanded = string.IsNullOrEmpty(command)
            ? string.Empty
            : SafeExpand(command);

        var (children, cascading) = depth >= 4
            ? (Array.Empty<MenuEntry>() as IReadOnlyList<MenuEntry>, CascadingMode.None)
            : ParseChildren(verbLoc, rawValues, sourceClassLabel, depth + 1);

        // Also resolve DLL path when ExplorerCommandHandler is registered.
        string? dllPath = null;
        string? handlerName = null;
        if (!string.IsNullOrWhiteSpace(explorerCommandHandler))
        {
            var norm = MenuEntry.NormalizeClsid(explorerCommandHandler);
            if (norm is not null)
                (handlerName, dllPath) = ResolveClsidMetadata(norm);
        }

        return new MenuEntry
        {
            Id = $"verb:{verbLoc.NormalizeKey()}",
            Kind = MenuEntryKind.ClassicVerb,
            DisplayName = displayName,
            CleanDisplayName = cleanName.Length > 0 ? cleanName : displayName,
            KeyName = verbName,
            CanonicalVerb = verbName,
            Command = command,
            ExpandedCommand = expanded,
            IconExpression = string.IsNullOrEmpty(icon) ? null : icon,
            MuiVerb = muiVerb,
            Position = string.IsNullOrEmpty(position) ? null : position,
            IsExtended = hasExtended,
            HasLuaShield = hasLuaShield,
            SeparatorBefore = hasSepBefore,
            SeparatorAfter = hasSepAfter,
            AppliesTo = string.IsNullOrEmpty(appliesTo) ? null : appliesTo,
            IsNeverDefault = hasNeverDefault,
            DelegateExecute = MenuEntry.NormalizeClsid(delegateExecute) ?? (string.IsNullOrEmpty(delegateExecute) ? null : delegateExecute),
            ExplorerCommandHandler = MenuEntry.NormalizeClsid(explorerCommandHandler) ?? (string.IsNullOrEmpty(explorerCommandHandler) ? null : explorerCommandHandler),
            Clsid = MenuEntry.NormalizeClsid(explorerCommandHandler ?? delegateExecute),
            DllPath = dllPath,
            HandlerFriendlyName = handlerName,
            Location = verbLoc,
            SourceClassLabel = sourceClassLabel,
            IsDisabled = isDisabled,
            DisableReason = disableReason,
            HasNoStoredLabel = hasNoStoredLabel,
            IsSystemCritical = MenuTextNormalizer.IsSystemCriticalVerb(verbName),
            IsSharedCommandStore = isSharedCommandStore,
            HasVelocityCondition = hasVelocity,
            VelocityId = hideVel ?? showVel,
            Cascading = cascading,
            RawValues = rawValues,
            Children = children,
            SubCommandsOwnerLocation = subCommandsOwner,
        };
    }

    private (IReadOnlyList<MenuEntry> Children, CascadingMode Mode) ParseChildren(
        RegistryLocation verbLoc,
        IReadOnlyList<RegistryRawValue> rawValues,
        string sourceClassLabel,
        int depth)
    {
        // 1) SubCommands (CommandStore references)
        var subCommandsVal = rawValues.FirstOrDefault(v =>
            string.Equals(v.Name, "SubCommands", StringComparison.OrdinalIgnoreCase))?.Value;
        if (subCommandsVal is not null)
        {
            var children = new List<MenuEntry>();
            foreach (var name in ExpandSubCommands(subCommandsVal))
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var childLoc = FindCommandStoreVerb(name);
                if (childLoc is null) continue;
                children.Add(ParseVerb(
                    childLoc.Value, name, "CommandStore", depth,
                    isSharedCommandStore: true, subCommandsOwner: verbLoc));
            }
            return (SortByPosition(children), CascadingMode.SubCommands);
        }

        // 2) ExtendedSubCommandsKey
        var extKeyPath = rawValues.FirstOrDefault(v =>
            string.Equals(v.Name, "ExtendedSubCommandsKey", StringComparison.OrdinalIgnoreCase))?.Value as string;
        if (!string.IsNullOrWhiteSpace(extKeyPath))
        {
            var children = ParseExtendedSubCommandsKey(extKeyPath, sourceClassLabel, depth);
            if (children.Count > 0)
                return (SortByPosition(children), CascadingMode.ExtendedSubCommandsKey);
        }

        // 3) Nested \shell subkey
        var nestedShell = verbLoc.Child("shell");
        if (!_store.KeyExists(nestedShell.Hive, nestedShell.SubKey))
            return (Array.Empty<MenuEntry>(), CascadingMode.None);

        var nestedChildren = new List<MenuEntry>();
        foreach (var childName in _store.GetSubKeyNames(nestedShell.Hive, nestedShell.SubKey))
        {
            nestedChildren.Add(ParseVerb(
                nestedShell.Child(childName), childName, sourceClassLabel, depth,
                isSharedCommandStore: false, subCommandsOwner: null));
        }

        return nestedChildren.Count == 0
            ? (Array.Empty<MenuEntry>(), CascadingMode.None)
            : (SortByPosition(nestedChildren), CascadingMode.NestedShell);
    }

    private List<MenuEntry> ParseExtendedSubCommandsKey(string keyPath, string sourceClassLabel, int depth)
    {
        var candidates = new[]
        {
            new RegistryLocation(RegistryHive.CurrentUser, $@"Software\Classes\{keyPath}"),
            new RegistryLocation(RegistryHive.LocalMachine, $@"SOFTWARE\Classes\{keyPath}"),
            new RegistryLocation(RegistryHive.ClassesRoot, keyPath),
        };

        foreach (var root in candidates)
        {
            if (!_store.KeyExists(root.Hive, root.SubKey)) continue;
            var shellRoot = root.Child("shell");
            var effective = _store.KeyExists(shellRoot.Hive, shellRoot.SubKey) ? shellRoot : root;
            var children = new List<MenuEntry>();
            foreach (var childName in _store.GetSubKeyNames(effective.Hive, effective.SubKey))
            {
                children.Add(ParseVerb(
                    effective.Child(childName), childName, sourceClassLabel, depth,
                    isSharedCommandStore: false, subCommandsOwner: null));
            }
            if (children.Count > 0) return children;
        }
        return new List<MenuEntry>();
    }

    private RegistryLocation? FindCommandStoreVerb(string verb)
    {
        var candidates = new[]
        {
            new RegistryLocation(RegistryHive.LocalMachine, $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\CommandStore\shell\{verb}"),
            new RegistryLocation(RegistryHive.CurrentUser, $@"Software\Microsoft\Windows\CurrentVersion\Explorer\CommandStore\shell\{verb}"),
            new RegistryLocation(RegistryHive.ClassesRoot, $@"CommandStore\shell\{verb}"),
        };
        foreach (var c in candidates)
            if (_store.KeyExists(c.Hive, c.SubKey)) return c;
        return null;
    }

    private static IEnumerable<string> ExpandSubCommands(object value) => value switch
    {
        string[] arr => arr.Select(s => s.Trim()),
        string single => single.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()),
        _ => Array.Empty<string>(),
    };

    private string ResolveDisplayName(string? muiVerb, string? defaultName, string verbName, string? explorerCommandHandler)
    {
        if (!string.IsNullOrEmpty(muiVerb))
        {
            var resolved = MuiResourceResolver.IsIndirectReference(muiVerb)
                ? MuiResourceResolver.Resolve(muiVerb)
                : muiVerb;
            if (!string.IsNullOrEmpty(resolved) && !MuiResourceResolver.IsIndirectReference(resolved))
                return resolved;
        }

        if (!string.IsNullOrEmpty(defaultName))
        {
            var resolved = MuiResourceResolver.IsIndirectReference(defaultName)
                ? MuiResourceResolver.Resolve(defaultName)
                : defaultName;
            if (!string.IsNullOrEmpty(resolved) && !MuiResourceResolver.IsIndirectReference(resolved))
                return resolved;
        }

        if (!string.IsNullOrWhiteSpace(explorerCommandHandler))
        {
            var known = MenuTextNormalizer.ResolveKnownClsid(explorerCommandHandler);
            if (!string.IsNullOrEmpty(known)) return known;

            var norm = MenuEntry.NormalizeClsid(explorerCommandHandler);
            if (norm is not null)
            {
                var (name, _) = ResolveClsidMetadata(norm);
                if (!string.IsNullOrEmpty(name)) return name;
            }
        }

        var standard = MenuTextNormalizer.ResolveStandardVerb(verbName);
        return standard ?? verbName;
    }

    private (string? Name, string? DllPath) ResolveClsidMetadata(string normalizedClsid)
    {
        var name = _store.GetStringValue(RegistryHive.ClassesRoot, $@"CLSID\{normalizedClsid}", string.Empty);
        if (!string.IsNullOrWhiteSpace(name))
        {
            if (name.StartsWith('{')) name = null;
            else if (MuiResourceResolver.IsIndirectReference(name))
                name = MuiResourceResolver.Resolve(name);
        }

        var dll = _store.GetStringValue(RegistryHive.ClassesRoot, $@"CLSID\{normalizedClsid}\InprocServer32", string.Empty)
            ?? _store.GetStringValue(RegistryHive.ClassesRoot, $@"CLSID\{normalizedClsid}\LocalServer32", string.Empty);

        return (string.IsNullOrWhiteSpace(name) ? null : name, string.IsNullOrWhiteSpace(dll) ? null : dll);
    }

    private static MenuEntry CloneWithShadowed(MenuEntry e, IReadOnlyList<RegistryLocation> shadowed) =>
        new()
        {
            Id = e.Id,
            Kind = e.Kind,
            DisplayName = e.DisplayName,
            CleanDisplayName = e.CleanDisplayName,
            KeyName = e.KeyName,
            CanonicalVerb = e.CanonicalVerb,
            HelpText = e.HelpText,
            Command = e.Command,
            ExpandedCommand = e.ExpandedCommand,
            IconExpression = e.IconExpression,
            MuiVerb = e.MuiVerb,
            Position = e.Position,
            IsExtended = e.IsExtended,
            HasLuaShield = e.HasLuaShield,
            SeparatorBefore = e.SeparatorBefore,
            SeparatorAfter = e.SeparatorAfter,
            AppliesTo = e.AppliesTo,
            IsNeverDefault = e.IsNeverDefault,
            DelegateExecute = e.DelegateExecute,
            ExplorerCommandHandler = e.ExplorerCommandHandler,
            Clsid = e.Clsid,
            DllPath = e.DllPath,
            HandlerFriendlyName = e.HandlerFriendlyName,
            Location = e.Location,
            ShadowedLocations = shadowed,
            SourceClassLabel = e.SourceClassLabel,
            IsDisabled = e.IsDisabled,
            DisableReason = e.DisableReason,
            HasNoStoredLabel = e.HasNoStoredLabel,
            IsSystemCritical = e.IsSystemCritical,
            IsSharedCommandStore = e.IsSharedCommandStore,
            HasVelocityCondition = e.HasVelocityCondition,
            VelocityId = e.VelocityId,
            Cascading = e.Cascading,
            Origin = e.Origin,
            RawValues = e.RawValues,
            Children = e.Children,
            SubCommandsOwnerLocation = e.SubCommandsOwnerLocation,
        };

    private static string SafeExpand(string command)
    {
        try { return Environment.ExpandEnvironmentVariables(command); }
        catch { return command; }
    }

    public static IReadOnlyList<MenuEntry> SortByPosition(IEnumerable<MenuEntry> items) =>
        items
            .Select((item, index) => (item, index))
            .OrderBy(t => PositionRank(t.item.Position))
            .ThenBy(t => t.index)
            .Select(t => t.item)
            .ToList();

    private static int PositionRank(string? position)
    {
        if (string.IsNullOrWhiteSpace(position)) return 1;
        if (position.Equals("Top", StringComparison.OrdinalIgnoreCase)) return 0;
        if (position.Equals("Bottom", StringComparison.OrdinalIgnoreCase)) return 2;
        return 1;
    }
}
