using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;

namespace RCMenuManager.Core.Management;

public sealed class PresetManager
{
    internal const string EmbeddedResourceName = "RCMenuManager.Resources.presets.json";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly ClassicVerbScanner _verbScanner;
    private readonly MenuMutationService _mutations;
    private readonly string _builtInDiskPath;
    private readonly bool _useEmbeddedDefault;

    public string UserPresetsPath { get; }

    public PresetManager(ClassicVerbScanner verbScanner, MenuMutationService mutations)
        : this(
            verbScanner,
            mutations,
            Path.Combine(AppContext.BaseDirectory, "Resources", "presets.json"),
            DefaultUserPresetsPath(),
            useEmbeddedDefault: true)
    {
    }

    public PresetManager(
        ClassicVerbScanner verbScanner,
        MenuMutationService mutations,
        string builtInDiskPath,
        string userPresetsPath,
        bool useEmbeddedDefault = false)
    {
        _verbScanner = verbScanner;
        _mutations = mutations;
        _builtInDiskPath = builtInDiskPath;
        _useEmbeddedDefault = useEmbeddedDefault;
        UserPresetsPath = userPresetsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(userPresetsPath))!);
    }

    public static string DefaultUserPresetsPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RCMenuManager", "presets.json");

    public PresetCatalog Load()
    {
        var byKey = new Dictionary<string, PresetDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in ReadBuiltIn())
            byKey[KeyOf(p)] = p;
        foreach (var u in ReadFileSafe(UserPresetsPath))
            byKey[KeyOf(u)] = u;

        return new PresetCatalog
        {
            Version = "1.0",
            Presets = byKey.Values
                .OrderBy(p => p.Scope, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.VerbName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };
    }

    public bool IsApplied(PresetDefinition preset)
    {
        var scope = ScopeDefinition.FromScopeId(preset.Scope);
        return _verbScanner.FindVerbInScope(scope, preset.VerbName) is not null;
    }

    public void Apply(PresetDefinition preset, bool overwrite)
    {
        var scope = ScopeDefinition.FromScopeId(preset.Scope);
        var hkcuShell = new RegistryLocation(RegistryHive.CurrentUser, scope.HkcuShellSubKey);
        var targetLoc = hkcuShell.Child(preset.VerbName);

        var existing = _verbScanner.FindVerbInScope(scope, preset.VerbName);
        if (existing is not null && !string.Equals(existing.Value.NormalizeKey(), targetLoc.NormalizeKey(), StringComparison.OrdinalIgnoreCase))
        {
            throw new PresetConflictException(preset.Scope, preset.VerbName);
        }

        var draft = new VerbDraft
        {
            VerbName = preset.VerbName,
            DisplayName = preset.DisplayName,
            OriginalDisplayName = preset.DisplayName,
            Command = preset.Command,
            IconExpression = preset.Icon,
            IsExtended = preset.Extended,
            Position = string.IsNullOrWhiteSpace(preset.Position) ? "Default" : preset.Position,
            IsParentOnly = false,
        };

        try
        {
            _mutations.CreateRootVerb(hkcuShell, scope.ScopeId, draft);
        }
        catch (RegistryConflictException)
        {
            if (!overwrite) throw new PresetConflictException(preset.Scope, preset.VerbName);
            _mutations.DeleteClassicVerb(targetLoc, scope.ScopeId, preset.VerbName);
            _mutations.CreateRootVerb(hkcuShell, scope.ScopeId, draft);
        }
    }

    internal static List<PresetDefinition> ReadEmbeddedDefault()
    {
        try
        {
            using var stream = typeof(PresetManager).Assembly.GetManifestResourceStream(EmbeddedResourceName);
            if (stream is null) return new List<PresetDefinition>();
            return JsonSerializer.Deserialize<PresetCatalog>(stream, JsonOpts)?.Presets ?? new List<PresetDefinition>();
        }
        catch
        {
            return new List<PresetDefinition>();
        }
    }

    private List<PresetDefinition> ReadBuiltIn()
    {
        if (!string.IsNullOrEmpty(_builtInDiskPath) && File.Exists(_builtInDiskPath))
        {
            var onDisk = ReadFileSafe(_builtInDiskPath);
            if (onDisk.Count > 0) return onDisk;
        }
        return _useEmbeddedDefault ? ReadEmbeddedDefault() : new List<PresetDefinition>();
    }

    private static List<PresetDefinition> ReadFileSafe(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new List<PresetDefinition>();
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<PresetCatalog>(stream, JsonOpts)?.Presets ?? new List<PresetDefinition>();
        }
        catch
        {
            try { File.Move(path, path + ".bak", overwrite: true); } catch { }
            return new List<PresetDefinition>();
        }
    }

    private static string KeyOf(PresetDefinition p) =>
        $"{(p.Scope ?? string.Empty).Trim()}|{(p.VerbName ?? string.Empty).Trim()}".ToLowerInvariant();
}
