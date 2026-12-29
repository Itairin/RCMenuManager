using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RCMenuManager.Domain;

/// <summary>
/// Unified domain model for EVERY Windows context-menu entry:
/// classic registry verbs, COM shellex handlers, Win11 MSIX/Sparse-MSIX
/// <c>IExplorerCommand</c> verbs, ShellNew templates, SendTo shortcuts,
/// and Explorer internal rows.
/// </summary>
public sealed class MenuEntry
{
    public string Id { get; init; } = string.Empty;
    public MenuEntryKind Kind { get; init; }

    public string DisplayName { get; init; } = string.Empty;
    public string CleanDisplayName { get; init; } = string.Empty;
    public string KeyName { get; init; } = string.Empty;
    public string? CanonicalVerb { get; init; }
    public string? HelpText { get; init; }

    // Classic verb properties
    public string Command { get; init; } = string.Empty;
    public string ExpandedCommand { get; init; } = string.Empty;
    public string? IconExpression { get; init; }
    public string? MuiVerb { get; init; }
    public string? Position { get; init; }
    public bool IsExtended { get; init; }
    public bool HasLuaShield { get; init; }
    public bool SeparatorBefore { get; init; }
    public bool SeparatorAfter { get; init; }
    public string? AppliesTo { get; init; }
    public bool IsNeverDefault { get; init; }
    public string? DelegateExecute { get; init; }
    public string? ExplorerCommandHandler { get; init; }

    // COM / MSIX properties
    public string? Clsid { get; init; }
    public string? DllPath { get; init; }
    public string? HandlerFriendlyName { get; init; }
    public string? PackageFullName { get; init; }
    public string? PackageFamilyName { get; init; }
    public string? AppDisplayName { get; init; }
    public string? ManifestPath { get; init; }
    public string? TargetItemTypes { get; init; }

    // ShellNew / SendTo properties
    public string? FilePath { get; init; }
    public string? ShortcutTarget { get; init; }
    public string? ShortcutArguments { get; init; }
    public string? ShellNewType { get; init; }
    public string? ShellNewValue { get; init; }

    // Registry coordinate & inheritance
    public RegistryLocation? Location { get; init; }
    public IReadOnlyList<RegistryLocation> ShadowedLocations { get; init; } = Array.Empty<RegistryLocation>();
    public string? SourceClassLabel { get; init; }

    // Visibility & suppression state
    public bool IsDisabled { get; init; }
    public DisableMechanism DisableReason { get; init; } = DisableMechanism.None;
    public bool IsBlockedGlobally { get; init; }
    public bool IsBlockedInHkcu { get; init; }
    public bool IsBlockedInHklm { get; init; }
    public bool IsPerScopeDisabled { get; init; }
    public bool IsVisibleInShellMenu { get; init; }
    public bool NotInShellMenu { get; init; }
    public bool HasNoStoredLabel { get; init; }
    public bool IsSystemCritical { get; init; }
    public bool IsSharedCommandStore { get; init; }
    public bool HasVelocityCondition { get; init; }
    public uint? VelocityId { get; init; }

    // Cascading & provenance
    public CascadingMode Cascading { get; init; } = CascadingMode.None;
    public MenuEntryOrigin Origin { get; init; } = MenuEntryOrigin.Unknown;
    public IReadOnlyList<RegistryRawValue> RawValues { get; init; } = Array.Empty<RegistryRawValue>();
    public IReadOnlyList<MenuEntry> Children { get; init; } = Array.Empty<MenuEntry>();

    // Optional parent coordinate when this entry is a SubCommands child
    public RegistryLocation? SubCommandsOwnerLocation { get; init; }

    // Derived capabilities
    public bool HasChildren => Children.Count > 0;
    public bool HasDelegateExecute => !string.IsNullOrEmpty(DelegateExecute);
    public bool IsParentOnly => Kind == MenuEntryKind.ClassicVerb && string.IsNullOrEmpty(Command) && !HasDelegateExecute && Children.Count > 0;
    public bool HasClsid => !string.IsNullOrWhiteSpace(Clsid);

    public bool CanEditProperties => Kind is MenuEntryKind.ClassicVerb or MenuEntryKind.ShellNew or MenuEntryKind.SendTo;
    public bool CanEditCommand => Kind == MenuEntryKind.ClassicVerb && !HasDelegateExecute && !IsParentOnly;
    public bool CanToggleEnable => Kind switch
    {
        MenuEntryKind.ClassicVerb => Location is not null,
        MenuEntryKind.ShellExtension => HasClsid || Location is not null,
        MenuEntryKind.PackagedCommand => HasClsid,
        MenuEntryKind.ShellNew => Location is not null,
        MenuEntryKind.SendTo => !string.IsNullOrEmpty(FilePath),
        _ => false,
    };
    public bool CanTogglePerScope => Kind == MenuEntryKind.ShellExtension && Location is not null;
    public bool CanDelete => Kind switch
    {
        MenuEntryKind.ClassicVerb => Location is not null,
        MenuEntryKind.ShellExtension => Location is not null,
        MenuEntryKind.ShellNew => Location is not null,
        MenuEntryKind.SendTo => !string.IsNullOrEmpty(FilePath),
        _ => false,
    };
    public bool CanAddChild => Kind == MenuEntryKind.ClassicVerb && Location is not null
        && (string.IsNullOrEmpty(Command) || Cascading == CascadingMode.NestedShell);
    public bool CanEditRawValues => Location is not null && Kind != MenuEntryKind.ExplorerBuiltIn && Kind != MenuEntryKind.SendTo;
    public bool RequiresExplorerRestartOnToggle => Kind is MenuEntryKind.ShellExtension or MenuEntryKind.PackagedCommand;

    public string RegistryPath => Location?.FullPath ?? string.Empty;

    public MenuEntry With(
        MenuEntryOrigin? origin = null,
        bool? isVisibleInShellMenu = null,
        bool? notInShellMenu = null,
        string? canonicalVerb = null,
        string? helpText = null,
        IReadOnlyList<MenuEntry>? children = null,
        string? displayName = null,
        string? cleanDisplayName = null) =>
        new()
        {
            Id = Id,
            Kind = Kind,
            DisplayName = displayName ?? DisplayName,
            CleanDisplayName = cleanDisplayName ?? CleanDisplayName,
            KeyName = KeyName,
            CanonicalVerb = canonicalVerb ?? CanonicalVerb,
            HelpText = helpText ?? HelpText,
            Command = Command,
            ExpandedCommand = ExpandedCommand,
            IconExpression = IconExpression,
            MuiVerb = MuiVerb,
            Position = Position,
            IsExtended = IsExtended,
            HasLuaShield = HasLuaShield,
            SeparatorBefore = SeparatorBefore,
            SeparatorAfter = SeparatorAfter,
            AppliesTo = AppliesTo,
            IsNeverDefault = IsNeverDefault,
            DelegateExecute = DelegateExecute,
            ExplorerCommandHandler = ExplorerCommandHandler,
            Clsid = Clsid,
            DllPath = DllPath,
            HandlerFriendlyName = HandlerFriendlyName,
            PackageFullName = PackageFullName,
            PackageFamilyName = PackageFamilyName,
            AppDisplayName = AppDisplayName,
            ManifestPath = ManifestPath,
            TargetItemTypes = TargetItemTypes,
            FilePath = FilePath,
            ShortcutTarget = ShortcutTarget,
            ShortcutArguments = ShortcutArguments,
            ShellNewType = ShellNewType,
            ShellNewValue = ShellNewValue,
            Location = Location,
            ShadowedLocations = ShadowedLocations,
            SourceClassLabel = SourceClassLabel,
            IsDisabled = IsDisabled,
            DisableReason = DisableReason,
            IsBlockedGlobally = IsBlockedGlobally,
            IsBlockedInHkcu = IsBlockedInHkcu,
            IsBlockedInHklm = IsBlockedInHklm,
            IsPerScopeDisabled = IsPerScopeDisabled,
            IsVisibleInShellMenu = isVisibleInShellMenu ?? IsVisibleInShellMenu,
            NotInShellMenu = notInShellMenu ?? NotInShellMenu,
            HasNoStoredLabel = HasNoStoredLabel,
            IsSystemCritical = IsSystemCritical,
            IsSharedCommandStore = IsSharedCommandStore,
            HasVelocityCondition = HasVelocityCondition,
            VelocityId = VelocityId,
            Cascading = Cascading,
            Origin = origin ?? Origin,
            RawValues = RawValues,
            Children = children ?? Children,
            SubCommandsOwnerLocation = SubCommandsOwnerLocation,
        };

    public override string ToString() => $"{DisplayName} [{Kind}] ({KeyName})";

    private static readonly Regex GuidPattern = new(
        @"\{?[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}?",
        RegexOptions.Compiled);

    /// <summary>Normalizes a CLSID string to braced uppercase <c>{XXXXXXXX-...}</c>, or null if invalid.</summary>
    public static string? NormalizeClsid(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = GuidPattern.Match(raw);
        if (!m.Success) return null;
        return Guid.TryParse(m.Value, out var g) ? g.ToString("B").ToUpperInvariant() : null;
    }
}
