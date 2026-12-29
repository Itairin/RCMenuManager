using System;

namespace RCMenuManager.Domain;

/// <summary>All 9 supported context-menu scopes (including ShellNew and SendTo).</summary>
public enum ScopeKind
{
    AllFiles,
    Folder,
    FolderBackground,
    Desktop,
    Drive,
    AllFilesystemObjects,
    FileExtension,
    ShellNew,
    SendTo,
}

/// <summary>
/// Concrete scope currently selected by the user.
/// </summary>
public sealed class ScopeDefinition : IEquatable<ScopeDefinition>
{
    public ScopeKind Kind { get; }
    public string? Extension { get; }
    public string? ProgId { get; }
    public string? PerceivedType { get; }
    public string DisplayName { get; }

    private ScopeDefinition(
        ScopeKind kind,
        string displayName,
        string? extension = null,
        string? progId = null,
        string? perceivedType = null)
    {
        Kind = kind;
        DisplayName = displayName;
        Extension = extension;
        ProgId = progId;
        PerceivedType = perceivedType;
    }

    public static ScopeDefinition AllFiles { get; } = new(ScopeKind.AllFiles, "所有文件 (*)");
    public static ScopeDefinition Folder { get; } = new(ScopeKind.Folder, "文件夹 (Directory)");
    public static ScopeDefinition FolderBackground { get; } = new(ScopeKind.FolderBackground, "文件夹空白处 (Directory\\Background)");
    public static ScopeDefinition Desktop { get; } = new(ScopeKind.Desktop, "桌面空白处 (Desktop)");
    public static ScopeDefinition Drive { get; } = new(ScopeKind.Drive, "驱动器 (Drive)");
    public static ScopeDefinition AllFilesystemObjects { get; } = new(ScopeKind.AllFilesystemObjects, "文件与文件夹 (AllFilesystemObjects)");
    public static ScopeDefinition ShellNew { get; } = new(ScopeKind.ShellNew, "新建菜单 (ShellNew)");
    public static ScopeDefinition SendTo { get; } = new(ScopeKind.SendTo, "发送到菜单 (SendTo)");

    public static ScopeDefinition ForExtension(string extension, string? progId = null, string? perceivedType = null)
    {
        if (string.IsNullOrWhiteSpace(extension))
            throw new ArgumentException("扩展名不能为空。", nameof(extension));
        var ext = extension.Trim();
        if (!ext.StartsWith('.')) ext = "." + ext;
        ext = ext.ToLowerInvariant();
        var label = string.IsNullOrEmpty(progId)
            ? $"{ext} 文件"
            : $"{ext} 文件 ({progId})";
        return new ScopeDefinition(ScopeKind.FileExtension, label, ext, progId, perceivedType);
    }

    /// <summary>Stable identifier used in settings, presets, audit logs, and <c>--scope=</c>.</summary>
    public string ScopeId => Kind switch
    {
        ScopeKind.AllFiles => "AllFiles",
        ScopeKind.Folder => "Folder",
        ScopeKind.FolderBackground => "FolderBackground",
        ScopeKind.Desktop => "Desktop",
        ScopeKind.Drive => "Drive",
        ScopeKind.AllFilesystemObjects => "AllFilesystemObjects",
        ScopeKind.FileExtension => $"FileExt:{Extension}",
        ScopeKind.ShellNew => "ShellNew",
        ScopeKind.SendTo => "SendTo",
        _ => Kind.ToString(),
    };

    /// <summary>True for scopes that support classic root verb creation &amp; shell preview.</summary>
    public bool IsShellContextScope => Kind is not (ScopeKind.ShellNew or ScopeKind.SendTo);

    /// <summary>Default shell subkey (under Classes root) where new verbs are created.</summary>
    public string DefaultShellSubKey => Kind switch
    {
        ScopeKind.AllFiles => @"*\shell",
        ScopeKind.AllFilesystemObjects => @"AllFilesystemObjects\shell",
        ScopeKind.Folder => @"Directory\shell",
        ScopeKind.FolderBackground => @"Directory\Background\shell",
        ScopeKind.Drive => @"Drive\shell",
        ScopeKind.Desktop => @"DesktopBackground\Shell",
        ScopeKind.FileExtension => string.IsNullOrEmpty(ProgId) ? $@"{Extension}\shell" : $@"{ProgId}\shell",
        _ => @"*\shell",
    };

    public string HkcuShellSubKey => $@"Software\Classes\{DefaultShellSubKey}";
    public string HklmShellSubKey => $@"SOFTWARE\Classes\{DefaultShellSubKey}";

    public static ScopeDefinition FromScopeId(string? id, string? progId = null, string? perceivedType = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return AllFiles;
        if (id.StartsWith("FileExt:", StringComparison.OrdinalIgnoreCase))
        {
            var ext = id["FileExt:".Length..];
            return ForExtension(ext, progId, perceivedType);
        }
        return id switch
        {
            "AllFiles" => AllFiles,
            "Folder" => Folder,
            "FolderBackground" => FolderBackground,
            "Desktop" => Desktop,
            "Drive" => Drive,
            "AllFilesystemObjects" => AllFilesystemObjects,
            "ShellNew" => ShellNew,
            "SendTo" => SendTo,
            _ => AllFiles,
        };
    }

    public bool Equals(ScopeDefinition? other)
    {
        if (other is null) return false;
        return Kind == other.Kind
            && string.Equals(Extension, other.Extension, StringComparison.OrdinalIgnoreCase)
            && string.Equals(ProgId, other.ProgId, StringComparison.OrdinalIgnoreCase);
    }

    public override bool Equals(object? obj) => obj is ScopeDefinition s && Equals(s);

    public override int GetHashCode() =>
        HashCode.Combine(Kind, Extension?.ToLowerInvariant(), ProgId?.ToLowerInvariant());

    public override string ToString() => DisplayName;
}
