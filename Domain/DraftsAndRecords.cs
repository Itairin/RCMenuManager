using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace RCMenuManager.Domain;

/// <summary>Mutable draft for creating or editing a classic registry verb.</summary>
public sealed class VerbDraft
{
    public string VerbName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string OriginalDisplayName { get; set; } = string.Empty;
    public bool HasInferredName { get; set; }
    public bool HasMuiVerb { get; set; }
    public string Command { get; set; } = string.Empty;
    public bool UseExpandStringCommand { get; set; }
    public string? IconExpression { get; set; }
    public string Position { get; set; } = "Default";
    public bool IsExtended { get; set; }
    public bool HasLuaShield { get; set; }
    public string? AppliesTo { get; set; }
    public bool SeparatorBefore { get; set; }
    public bool SeparatorAfter { get; set; }
    public bool IsParentOnly { get; set; }
}

/// <summary>Draft for creating or editing a ShellNew ("新建") entry.</summary>
public sealed class ShellNewDraft
{
    public string Extension { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>NullFile | FileName | Command</summary>
    public string Mode { get; set; } = "NullFile";
    public string Value { get; set; } = string.Empty;
    public string? IconPath { get; set; }
}

/// <summary>Draft for creating or editing a SendTo ("发送到") shortcut.</summary>
public sealed class SendToDraft
{
    public string DisplayName { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string? IconPath { get; set; }
}

/// <summary>One backup .reg snapshot on disk.</summary>
public sealed record BackupEntry(
    string FilePath,
    string FileName,
    DateTime Timestamp,
    string ScopeId,
    string KeyName,
    long SizeBytes,
    RegistryLocation? Location)
{
    public string DisplaySize => SizeBytes < 1024
        ? $"{SizeBytes} B"
        : $"{SizeBytes / 1024.0:F1} KB";

    public string RegistryPathText => Location?.FullPath ?? "（未识别路径）";
    public bool CanRestore => Location is not null;
}

/// <summary>One audited mutation record stored in JSONL.</summary>
public sealed record AuditRecord(
    DateTime TimestampUtc,
    string ScopeId,
    string KeyName,
    string Operation,
    RegistryHive Hive,
    string SubKey,
    string? BackupPath,
    bool Success,
    string? Error)
{
    public RegistryLocation Location => new(Hive, SubKey);
    public string RegistryPath => Location.FullPath;
    public string LocalTimeText => TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
}

/// <summary>Blocked CLSID entry from HKCU/HKLM Shell Extensions\Blocked.</summary>
public sealed record BlockedExtensionEntry(
    string Clsid,
    RegistryHive Hive,
    string FriendlyName,
    string DllPath,
    string? PackageFullName,
    string ReasonValue)
{
    public string HiveText => RegistryLocation.ShortHiveName(Hive);
    public string SourceDetail => !string.IsNullOrEmpty(PackageFullName)
        ? $"MSIX: {PackageFullName}"
        : !string.IsNullOrEmpty(DllPath) ? DllPath : "未知位置";
}

/// <summary>Preset catalog schema (matches embedded Resources\presets.json).</summary>
public sealed class PresetCatalog
{
    public string Version { get; set; } = "1.0";
    public List<PresetDefinition> Presets { get; set; } = new();
}

public sealed class PresetDefinition
{
    public string Scope { get; set; } = string.Empty;
    public string VerbName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public string? Icon { get; set; }
    public bool Extended { get; set; }
    public string Position { get; set; } = "Default";
    public string? Description { get; set; }
    public bool IsSystem { get; set; }
    public bool IsBuiltIn { get; set; }
}

/// <summary>Persisted user preferences.</summary>
public sealed class AppSettings
{
    public string? LastScopeId { get; set; }
    public bool ShowExtended { get; set; }
    public string? SelectedFilterMode { get; set; }
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 780;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double ListColumnRatio { get; set; } = 1.45;
}

/// <summary>Action serialized before UAC relaunch and replayed on <c>--resume</c>.</summary>
public sealed class PendingElevationAction
{
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = string.Empty;
    public RegistryHive Hive { get; set; }
    public string SubKey { get; set; } = string.Empty;
    public string ScopeId { get; set; } = string.Empty;
    public string KeyName { get; set; } = string.Empty;
    public bool Enable { get; set; }
    public bool IncludeCommand { get; set; }
    public bool AllowAclTakeover { get; set; }
    public bool RemoveFromSubCommandsOnly { get; set; }
    public string? SubCommandsOwnerPath { get; set; }
    public string? Clsid { get; set; }
    public string? BackupPath { get; set; }
    public string? RawValueName { get; set; }
    public RegistryValueKind RawValueKind { get; set; } = RegistryValueKind.String;
    public string? RawValueText { get; set; }
    public VerbDraft? VerbDraft { get; set; }
    public ShellNewDraft? ShellNewDraft { get; set; }
    public string? OriginalLocationPath { get; set; }
}

public static class PendingActionKinds
{
    public const string SaveVerb = "SaveVerb";
    public const string ToggleVerb = "ToggleVerb";
    public const string DeleteVerb = "DeleteVerb";
    public const string AddRootVerb = "AddRootVerb";
    public const string AddChildVerb = "AddChildVerb";
    public const string SetRawValue = "SetRawValue";
    public const string DeleteRawValue = "DeleteRawValue";
    public const string RestoreBackup = "RestoreBackup";
    public const string ToggleShellExtPerScope = "ToggleShellExtPerScope";
    public const string DeleteShellExt = "DeleteShellExt";
    public const string BlockClsid = "BlockClsid";
    public const string UnblockClsid = "UnblockClsid";
    public const string Win11Toggle = "Win11Toggle";
    public const string CreateShellNew = "CreateShellNew";
    public const string SaveShellNew = "SaveShellNew";
    public const string ToggleShellNew = "ToggleShellNew";
    public const string DeleteShellNew = "DeleteShellNew";
}

/// <summary>Domain exceptions raised by the write funnel.</summary>
public sealed class ElevationRequiredException : Exception
{
    public RegistryLocation Location { get; }
    public ElevationRequiredException(RegistryLocation location)
        : base($"需要管理员权限才能写入 {location.FullPath}。")
    {
        Location = location;
    }
}

public sealed class RegistryConflictException : Exception
{
    public RegistryLocation Location { get; }
    public RegistryConflictException(RegistryLocation location)
        : base($"目标注册表项已存在：{location.FullPath}。")
    {
        Location = location;
    }
}

public sealed class PresetConflictException : Exception
{
    public string ScopeId { get; }
    public string VerbName { get; }
    public PresetConflictException(string scopeId, string verbName)
        : base($"作用域 {scopeId} 中已存在菜单项 {verbName}。")
    {
        ScopeId = scopeId;
        VerbName = verbName;
    }
}
