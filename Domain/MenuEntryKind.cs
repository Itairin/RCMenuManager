namespace RCMenuManager.Domain;

/// <summary>Primary backing mechanism of a context-menu entry.</summary>
public enum MenuEntryKind
{
    ClassicVerb,
    ShellExtension,
    PackagedCommand,
    ShellNew,
    SendTo,
    ExplorerBuiltIn,
}

/// <summary>Human-facing provenance classification.</summary>
public enum MenuEntryOriginKind
{
    Unknown,
    ThisTool,
    CommandStore,
    SystemBuiltIn,
    Application,
    ShellExtensionCom,
    PackagedMsix,
    ExplorerCommandHandler,
    ExplorerInternal,
}

/// <summary>How a classic verb declares cascading sub-items.</summary>
public enum CascadingMode
{
    None,
    SubCommands,
    ExtendedSubCommandsKey,
    NestedShell,
}

/// <summary>Why an entry is currently suppressed / disabled.</summary>
public enum DisableMechanism
{
    None,
    ProgrammaticAccessOnly,
    LegacyDisable,
    VelocityHidden,
    BlockedClsidHkcu,
    BlockedClsidHklm,
    PerScopeRenamed,
    HiddenFileAttribute,
}

/// <summary>List filter chip mode.</summary>
public enum MenuFilterMode
{
    All,
    VisibleInMenu,
    DisabledOrHidden,
    ClassicVerbs,
    ExtensionsAndUwp,
}

/// <summary>Provenance badge + explanation shown in list rows and inspector.</summary>
public sealed record MenuEntryOrigin(
    MenuEntryOriginKind Kind,
    string Badge,
    string Detail,
    string? Evidence = null)
{
    public static MenuEntryOrigin Unknown { get; } = new(
        MenuEntryOriginKind.Unknown,
        string.Empty,
        "未识别到明确来源记录。",
        null);
}
