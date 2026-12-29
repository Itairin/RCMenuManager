using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Win32;
using RCMenuManager.Core.Scopes;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;

namespace RCMenuManager.Core.Discovery;

/// <summary>
/// Discovers Win11 MSIX &amp; Sparse-MSIX <c>fileExplorerContextMenus</c>
/// (<c>IExplorerCommand</c>) registrations from installed package manifests and
/// <c>PackagedCom</c>. Every entry is manageable via HKCU
/// <c>Shell Extensions\Blocked</c> (zero UAC required).
/// </summary>
public sealed class PackagedAppScanner
{
    private const string RepoPackagesKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private const string PackagedComKeyHkcu = @"Software\Classes\PackagedCom\Package";
    private const string PackagedComKeyHklm = @"SOFTWARE\Classes\PackagedCom\Package";

    private readonly IRegistryStore _store;
    private readonly ShellExtensionScanner _shellexScanner;
    private List<PackagedVerbRecord>? _catalogCache;
    private readonly object _gate = new();

    private sealed record PackagedVerbRecord(
        string PackageFullName,
        string PackageFamilyName,
        string AppName,
        string ItemType,
        string VerbId,
        string Clsid,
        string ManifestPath,
        string? DllPath);

    public PackagedAppScanner(IRegistryStore store, ShellExtensionScanner shellexScanner)
    {
        _store = store;
        _shellexScanner = shellexScanner;
    }

    public void Invalidate()
    {
        lock (_gate) _catalogCache = null;
    }

    public IReadOnlyList<MenuEntry> Scan(ScopeDefinition scope)
    {
        var plan = ScopeResolver.BuildPlan(scope);
        if (plan.PackagedItemTypes.Count == 0) return Array.Empty<MenuEntry>();

        var catalog = GetOrBuildCatalog();
        var (hkcuBlocked, hklmBlocked) = _shellexScanner.ReadBlockedClsids();

        var results = new List<MenuEntry>();
        var seenClsid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Prefer exact ItemType order (e.g. .pdf before *).
        foreach (var itemType in plan.PackagedItemTypes)
        {
            foreach (var rec in catalog)
            {
                if (!string.Equals(rec.ItemType, itemType, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!seenClsid.Add($"{rec.Clsid}|{rec.VerbId}"))
                    continue;

                var isBlockedHkcu = hkcuBlocked.Contains(rec.Clsid);
                var isBlockedHklm = hklmBlocked.Contains(rec.Clsid);
                var knownLabel = MenuTextNormalizer.ResolveKnownClsid(rec.Clsid)
                    ?? MenuTextNormalizer.ResolveMsixVerbLabel(rec.VerbId);
                var dllDesc = ShellExtensionScanner.ReadDllDescription(rec.DllPath);

                var displayName = !string.IsNullOrEmpty(knownLabel)
                    ? knownLabel
                    : !string.IsNullOrEmpty(dllDesc)
                        ? $"{dllDesc} ({rec.AppName})"
                        : !string.IsNullOrEmpty(rec.AppName)
                            ? $"{rec.AppName} · {rec.VerbId}"
                            : rec.VerbId;

                var disableReason = isBlockedHkcu
                    ? DisableMechanism.BlockedClsidHkcu
                    : isBlockedHklm
                        ? DisableMechanism.BlockedClsidHklm
                        : DisableMechanism.None;

                results.Add(new MenuEntry
                {
                    Id = $"msix:{rec.Clsid}|{rec.VerbId}|{scope.ScopeId}".ToLowerInvariant(),
                    Kind = MenuEntryKind.PackagedCommand,
                    DisplayName = displayName,
                    CleanDisplayName = MenuTextNormalizer.StripAccessKeys(displayName),
                    KeyName = rec.VerbId,
                    CanonicalVerb = rec.VerbId,
                    Clsid = rec.Clsid,
                    DllPath = rec.DllPath,
                    PackageFullName = rec.PackageFullName,
                    PackageFamilyName = rec.PackageFamilyName,
                    AppDisplayName = rec.AppName,
                    ManifestPath = rec.ManifestPath,
                    TargetItemTypes = rec.ItemType,
                    SourceClassLabel = $"MSIX {rec.ItemType}",
                    IsDisabled = isBlockedHkcu || isBlockedHklm,
                    DisableReason = disableReason,
                    IsBlockedGlobally = isBlockedHkcu || isBlockedHklm,
                    IsBlockedInHkcu = isBlockedHkcu,
                    IsBlockedInHklm = isBlockedHklm,
                    IconExpression = !string.IsNullOrEmpty(rec.DllPath) ? $"{rec.DllPath},0" : null,
                });
            }
        }

        return results;
    }

    public IReadOnlyList<MenuEntry> ScanAllPackages()
    {
        var catalog = GetOrBuildCatalog();
        var (hkcuBlocked, hklmBlocked) = _shellexScanner.ReadBlockedClsids();
        var results = new List<MenuEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in catalog.GroupBy(r => $"{r.Clsid}|{r.VerbId}", StringComparer.OrdinalIgnoreCase))
        {
            var rec = group.First();
            if (!seen.Add(group.Key)) continue;
            var itemTypes = string.Join(", ", group.Select(g => g.ItemType).Distinct(StringComparer.OrdinalIgnoreCase));
            var isBlockedHkcu = hkcuBlocked.Contains(rec.Clsid);
            var isBlockedHklm = hklmBlocked.Contains(rec.Clsid);
            var knownLabel = MenuTextNormalizer.ResolveKnownClsid(rec.Clsid)
                ?? MenuTextNormalizer.ResolveMsixVerbLabel(rec.VerbId);
            var displayName = !string.IsNullOrEmpty(knownLabel)
                ? knownLabel
                : $"{rec.AppName} · {rec.VerbId}";

            results.Add(new MenuEntry
            {
                Id = $"msix:{rec.Clsid}|{rec.VerbId}|all".ToLowerInvariant(),
                Kind = MenuEntryKind.PackagedCommand,
                DisplayName = displayName,
                CleanDisplayName = MenuTextNormalizer.StripAccessKeys(displayName),
                KeyName = rec.VerbId,
                CanonicalVerb = rec.VerbId,
                Clsid = rec.Clsid,
                DllPath = rec.DllPath,
                PackageFullName = rec.PackageFullName,
                PackageFamilyName = rec.PackageFamilyName,
                AppDisplayName = rec.AppName,
                ManifestPath = rec.ManifestPath,
                TargetItemTypes = itemTypes,
                IsDisabled = isBlockedHkcu || isBlockedHklm,
                IsBlockedGlobally = isBlockedHkcu || isBlockedHklm,
                IsBlockedInHkcu = isBlockedHkcu,
                IsBlockedInHklm = isBlockedHklm,
                DisableReason = isBlockedHkcu ? DisableMechanism.BlockedClsidHkcu
                    : isBlockedHklm ? DisableMechanism.BlockedClsidHklm
                    : DisableMechanism.None,
            });
        }
        return results;
    }

    public string? FindPackageNameForClsid(string clsid)
    {
        var norm = MenuEntry.NormalizeClsid(clsid);
        if (norm is null) return null;
        return GetOrBuildCatalog()
            .FirstOrDefault(r => string.Equals(r.Clsid, norm, StringComparison.OrdinalIgnoreCase))
            ?.PackageFullName;
    }

    private List<PackagedVerbRecord> GetOrBuildCatalog()
    {
        lock (_gate)
        {
            if (_catalogCache is not null) return _catalogCache;
            var built = new List<PackagedVerbRecord>();
            var pkgNames = _store.GetSubKeyNames(RegistryHive.CurrentUser, RepoPackagesKey);
            foreach (var pkgFullName in pkgNames)
            {
                var pkgKey = $@"{RepoPackagesKey}\{pkgFullName}";
                var rootFolder = _store.GetStringValue(RegistryHive.CurrentUser, pkgKey, "PackageRootFolder");
                var manifestPath = FindManifestPath(rootFolder, pkgFullName);
                if (manifestPath is null) continue;

                try
                {
                    var rawXml = File.ReadAllText(manifestPath);
                    if (!rawXml.Contains("fileExplorerContextMenus", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var parsed = ParseManifestXml(rawXml, pkgFullName, manifestPath, rootFolder);
                    built.AddRange(parsed);
                }
                catch
                {
                    // Skip unreadable package manifests.
                }
            }

            _catalogCache = built;
            return built;
        }
    }

    internal IReadOnlyList<MenuEntry> ParseManifestForTest(string xml, string packageFullName, string manifestPath, ScopeDefinition scope)
    {
        var records = ParseManifestXml(xml, packageFullName, manifestPath, Path.GetDirectoryName(manifestPath));
        var plan = ScopeResolver.BuildPlan(scope);
        var (hkcuBlocked, hklmBlocked) = _shellexScanner.ReadBlockedClsids();
        return records
            .Where(r => plan.PackagedItemTypes.Contains(r.ItemType, StringComparer.OrdinalIgnoreCase))
            .Select(r => new MenuEntry
            {
                Id = $"msix:{r.Clsid}|{r.VerbId}".ToLowerInvariant(),
                Kind = MenuEntryKind.PackagedCommand,
                DisplayName = MenuTextNormalizer.ResolveMsixVerbLabel(r.VerbId) ?? r.VerbId,
                CleanDisplayName = MenuTextNormalizer.ResolveMsixVerbLabel(r.VerbId) ?? r.VerbId,
                KeyName = r.VerbId,
                CanonicalVerb = r.VerbId,
                Clsid = r.Clsid,
                DllPath = r.DllPath,
                PackageFullName = r.PackageFullName,
                PackageFamilyName = r.PackageFamilyName,
                AppDisplayName = r.AppName,
                ManifestPath = r.ManifestPath,
                TargetItemTypes = r.ItemType,
                IsDisabled = hkcuBlocked.Contains(r.Clsid) || hklmBlocked.Contains(r.Clsid),
                IsBlockedGlobally = hkcuBlocked.Contains(r.Clsid) || hklmBlocked.Contains(r.Clsid),
                IsBlockedInHkcu = hkcuBlocked.Contains(r.Clsid),
                IsBlockedInHklm = hklmBlocked.Contains(r.Clsid),
                DisableReason = hkcuBlocked.Contains(r.Clsid) ? DisableMechanism.BlockedClsidHkcu
                    : hklmBlocked.Contains(r.Clsid) ? DisableMechanism.BlockedClsidHklm
                    : DisableMechanism.None,
            })
            .ToList();
    }

    private List<PackagedVerbRecord> ParseManifestXml(
        string rawXml,
        string pkgFullName,
        string manifestPath,
        string? rootFolder)
    {
        var results = new List<PackagedVerbRecord>();
        var doc = XDocument.Parse(rawXml);
        var root = doc.Root;
        if (root is null) return results;

        var identity = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Identity");
        var pkgName = identity?.Attribute("Name")?.Value ?? pkgFullName;
        var props = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
        var appDisplay = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
        if (string.IsNullOrWhiteSpace(appDisplay) || appDisplay.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            appDisplay = pkgName;

        // Build CLSID -> DLL map from <com:Class Id="..." Path="..."/> declarations inside manifest.
        var classDllMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.Descendants().Where(e => e.Name.LocalName == "Class"))
        {
            var id = MenuEntry.NormalizeClsid(el.Attribute("Id")?.Value);
            var relPath = el.Attribute("Path")?.Value;
            if (id is not null && !string.IsNullOrWhiteSpace(relPath))
            {
                var full = !string.IsNullOrEmpty(rootFolder)
                    ? Path.Combine(rootFolder, relPath)
                    : relPath;
                classDllMap[id] = full;
            }
        }

        foreach (var itemTypeEl in doc.Descendants().Where(e => e.Name.LocalName == "ItemType"))
        {
            var typeAttr = itemTypeEl.Attribute("Type")?.Value;
            if (string.IsNullOrWhiteSpace(typeAttr)) continue;

            foreach (var verbEl in itemTypeEl.Descendants().Where(e => e.Name.LocalName == "Verb"))
            {
                var verbId = verbEl.Attribute("Id")?.Value;
                var clsid = MenuEntry.NormalizeClsid(verbEl.Attribute("Clsid")?.Value);
                if (string.IsNullOrWhiteSpace(verbId) || clsid is null) continue;

                var dll = classDllMap.TryGetValue(clsid, out var fromXml)
                    ? fromXml
                    : ResolvePackagedComDll(pkgFullName, clsid, rootFolder);

                results.Add(new PackagedVerbRecord(
                    pkgFullName,
                    ExtractFamilyName(pkgFullName),
                    appDisplay,
                    typeAttr,
                    verbId,
                    clsid,
                    manifestPath,
                    dll));
            }
        }

        return results;
    }

    private string? ResolvePackagedComDll(string pkgFullName, string clsid, string? rootFolder)
    {
        foreach (var (hive, prefix) in new[]
        {
            (RegistryHive.CurrentUser, PackagedComKeyHkcu),
            (RegistryHive.LocalMachine, PackagedComKeyHklm),
        })
        {
            var clsKey = $@"{prefix}\{pkgFullName}\Class\{clsid}";
            var path = _store.GetStringValue(hive, clsKey, "DllPath");
            if (!string.IsNullOrWhiteSpace(path))
            {
                return Path.IsPathRooted(path) || string.IsNullOrEmpty(rootFolder)
                    ? path
                    : Path.Combine(rootFolder, path);
            }
        }
        return null;
    }

    private static string? FindManifestPath(string? rootFolder, string pkgFullName)
    {
        if (!string.IsNullOrWhiteSpace(rootFolder))
        {
            var candidate = Path.Combine(rootFolder, "AppxManifest.xml");
            if (File.Exists(candidate)) return candidate;
        }
        var windowsApps = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "WindowsApps", pkgFullName, "AppxManifest.xml");
        return File.Exists(windowsApps) ? windowsApps : null;
    }

    private static string ExtractFamilyName(string fullName)
    {
        var parts = fullName.Split('_');
        return parts.Length >= 5 ? $"{parts[0]}_{parts[^1]}" : fullName;
    }
}
