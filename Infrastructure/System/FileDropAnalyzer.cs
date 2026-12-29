using System;
using System.IO;
using Microsoft.Win32;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;

namespace RCMenuManager.Infrastructure.Platform;

public enum IdentifiedPathKind
{
    Unknown,
    File,
    Folder,
    Drive,
}

public sealed record IdentifiedPath(
    string Path,
    IdentifiedPathKind Kind,
    string? Extension,
    string? ProgId,
    string? PerceivedType);

/// <summary>
/// Identifies a dropped or picked path (Drive / Folder / File) and resolves
/// its effective ProgID and PerceivedType using Windows' exact precedence.
/// </summary>
public sealed class FileDropAnalyzer
{
    private readonly IRegistryStore _store;

    public FileDropAnalyzer(IRegistryStore store)
    {
        _store = store;
    }

    public IdentifiedPath Analyze(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new IdentifiedPath(string.Empty, IdentifiedPathKind.Unknown, null, null, null);

        if (IsDriveRoot(path))
            return new IdentifiedPath(path, IdentifiedPathKind.Drive, null, null, null);

        if (Directory.Exists(path))
            return new IdentifiedPath(path, IdentifiedPathKind.Folder, null, null, null);

        if (File.Exists(path))
        {
            var ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext))
                return new IdentifiedPath(path, IdentifiedPathKind.File, null, null, null);
            ext = ext.ToLowerInvariant();
            var progId = ResolveProgId(ext);
            var perceived = ResolvePerceivedType(ext, progId);
            return new IdentifiedPath(path, IdentifiedPathKind.File, ext, progId, perceived);
        }

        return new IdentifiedPath(path, IdentifiedPathKind.Unknown, null, null, null);
    }

    public string? ResolveProgId(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return null;
        var ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();

        // 1) Explorer UserChoice (modern Win10/11 association).
        var uc = _store.GetStringValue(
            RegistryHive.CurrentUser,
            $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoice",
            "ProgId");
        if (!string.IsNullOrWhiteSpace(uc)) return uc;

        // 2) Per-user class override.
        var hkcu = _store.GetStringValue(RegistryHive.CurrentUser, $@"Software\Classes\{ext}", string.Empty);
        if (!string.IsNullOrWhiteSpace(hkcu)) return hkcu;

        // 3) Machine-wide class.
        var hklm = _store.GetStringValue(RegistryHive.LocalMachine, $@"SOFTWARE\Classes\{ext}", string.Empty);
        if (!string.IsNullOrWhiteSpace(hklm)) return hklm;

        // 4) Merged HKCR fallback.
        var hkcr = _store.GetStringValue(RegistryHive.ClassesRoot, ext, string.Empty);
        return string.IsNullOrWhiteSpace(hkcr) ? null : hkcr;
    }

    public string? ResolvePerceivedType(string extension, string? progId)
    {
        if (string.IsNullOrWhiteSpace(extension)) return null;
        var ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();

        var fromExt = _store.GetStringValue(RegistryHive.ClassesRoot, ext, "PerceivedType");
        if (!string.IsNullOrWhiteSpace(fromExt)) return fromExt;

        if (!string.IsNullOrWhiteSpace(progId))
        {
            var fromProg = _store.GetStringValue(RegistryHive.ClassesRoot, progId, "PerceivedType");
            if (!string.IsNullOrWhiteSpace(fromProg)) return fromProg;
        }
        return null;
    }

    public ScopeDefinition BuildScopeForExtension(string extension)
    {
        var ext = extension.Trim();
        if (!ext.StartsWith('.')) ext = "." + ext;
        ext = ext.ToLowerInvariant();
        var progId = ResolveProgId(ext);
        var perceived = ResolvePerceivedType(ext, progId);
        return ScopeDefinition.ForExtension(ext, progId, perceived);
    }

    private static bool IsDriveRoot(string path)
    {
        if (path.Length is < 2 or > 3) return false;
        if (!char.IsLetter(path[0]) || path[1] != ':') return false;
        return path.Length == 2 || path[2] is '\\' or '/';
    }
}
