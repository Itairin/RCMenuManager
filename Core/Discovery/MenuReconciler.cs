using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Shell;

namespace RCMenuManager.Core.Discovery;

public sealed record ReconciledMenuResult(
    IReadOnlyList<MenuEntry> AllEntries,
    IReadOnlyDictionary<string, ImageSource> ShellIconsByEntryId,
    IReadOnlyList<ReconciledPreviewLink> LiveLinks);

public sealed record ReconciledPreviewLink(
    ShellMenuSnapshotNode Node,
    string? EntryId,
    IReadOnlyList<ReconciledPreviewLink> Children);

/// <summary>
/// Reconciles live Windows Explorer menu snapshots (normal + extended) with ALL
/// discovered backing entries (ClassicVerb, ShellExtension, PackagedCommand).
/// Matching order:
/// <list type="number">
/// <item>Exact <c>CanonicalVerb</c> (<c>GCS_VERBW</c>) vs classic verb / MSIX verb id.</item>
/// <item>Shell extension CLSID aliases / display name / friendly name / distinctive brand token.</item>
/// <item>Normalized display label vs classic verb (HKCU wins) &amp; MSIX command.</item>
/// <item>Unmatched live rows become <see cref="MenuEntryKind.ExplorerBuiltIn"/>.</item>
/// <item>All unshown / disabled / blocked backing entries are appended with
/// <c>NotInShellMenu = true</c> so 100% of real entries remain visible &amp; manageable.</item>
/// </list>
/// </summary>
public sealed class MenuReconciler
{
    private static readonly HashSet<string> GenericTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "files", "open", "menu", "shell", "context", "windows", "extension",
        "extensions", "handler", "handlers", "microsoft", "desktop", "folder", "drive",
        "command", "class", "shellext", "contextmenu", "ext", "app", "system", "explorer",
        "view", "edit", "send", "share", "with", "copy", "path", "property", "properties",
    };

    private static readonly char[] TokenSeparators =
        { ' ', '.', '_', '-', '\\', '/', '(', ')', '[', ']', '{', '}', ':', ';', ',', '·', '|' };

    private readonly EntryOriginClassifier _classifier;

    public MenuReconciler(EntryOriginClassifier classifier, IShellMenuInspector? inspector = null)
    {
        _classifier = classifier;
        _ = inspector;
    }

    public ReconciledMenuResult Reconcile(
        ScopeDefinition scope,
        IReadOnlyList<MenuEntry> classicVerbs,
        IReadOnlyList<MenuEntry> shellExtensions,
        IReadOnlyList<MenuEntry> packagedCommands,
        IReadOnlyList<ShellMenuSnapshotNode>? normalSnapshot,
        IReadOnlyList<ShellMenuSnapshotNode>? extendedSnapshot,
        string? targetPath = null)
    {
        _ = targetPath;
        var iconsById = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<MenuEntry>();
        var liveLinks = new List<ReconciledPreviewLink>();

        // Pre-compute caption & distinctive-token indices for shellex handlers.
        var shellexCaptions = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var shellexTokens = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var ext in shellExtensions)
        {
            var caps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddCap(string? raw)
            {
                var norm = MenuTextNormalizer.NormalizeForMatch(raw);
                if (norm.Length > 0) caps.Add(norm);
                AddDistinctiveTokens(raw, tokens);
            }

            AddCap(ext.DisplayName);
            AddCap(ext.CleanDisplayName);
            AddCap(ext.HandlerFriendlyName);
            if (!string.IsNullOrWhiteSpace(ext.KeyName) && !ext.KeyName.Trim().StartsWith('{'))
                AddCap(ext.KeyName);
            foreach (var alias in MenuTextNormalizer.GetClsidAliases(ext.Clsid))
                AddCap(alias);

            shellexCaptions[ext.Id] = caps;
            shellexTokens[ext.Id] = tokens;
        }

        // Pre-compute caption & distinctive-token indices for MSIX packaged commands.
        var msixCaptions = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var msixTokens = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pkg in packagedCommands)
        {
            var caps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddCap(string? raw)
            {
                var norm = MenuTextNormalizer.NormalizeForMatch(raw);
                if (norm.Length > 0) caps.Add(norm);
                AddDistinctiveTokens(raw, tokens);
            }

            AddCap(pkg.DisplayName);
            AddCap(pkg.CleanDisplayName);
            AddCap(pkg.KeyName);
            AddDistinctiveTokens(pkg.AppDisplayName, tokens);
            foreach (var alias in MenuTextNormalizer.GetClsidAliases(pkg.Clsid))
                AddCap(alias);

            msixCaptions[pkg.Id] = caps;
            msixTokens[pkg.Id] = tokens;
        }

        MenuEntry ClassifyDeep(MenuEntry e, bool visibleInMenu, bool notInShellMenu, string? canonicalVerb = null, string? helpText = null)
        {
            var origin = _classifier.Classify(e, scope.ScopeId);
            var children = e.Children.Count > 0
                ? e.Children.Select(c => ClassifyDeep(c, visibleInMenu, notInShellMenu)).ToList()
                : e.Children;
            return e.With(
                origin: origin,
                isVisibleInShellMenu: visibleInMenu,
                notInShellMenu: notInShellMenu,
                canonicalVerb: canonicalVerb ?? e.CanonicalVerb,
                helpText: helpText ?? e.HelpText,
                children: children);
        }

        MenuEntry? FindMatch(ShellMenuSnapshotNode node)
        {
            var verb = node.CanonicalVerb?.Trim();
            var label = MenuTextNormalizer.NormalizeForMatch(node.Text);

            // Pass 1: exact canonical verb (GCS_VERBW) against ClassicVerb, MSIX VerbId, or direct CLSID!
            if (!string.IsNullOrEmpty(verb))
            {
                var exactClassic = classicVerbs.FirstOrDefault(e =>
                    !usedIds.Contains(e.Id) &&
                    string.Equals(e.KeyName, verb, StringComparison.OrdinalIgnoreCase));
                if (exactClassic is not null) return exactClassic;

                var exactMsix = packagedCommands.FirstOrDefault(e =>
                    !usedIds.Contains(e.Id) &&
                    !e.IsDisabled &&
                    string.Equals(e.KeyName, verb, StringComparison.OrdinalIgnoreCase));
                if (exactMsix is not null) return exactMsix;

                var verbClsid = MenuEntry.NormalizeClsid(verb);
                if (verbClsid is not null)
                {
                    var clsidMsix = packagedCommands.FirstOrDefault(e =>
                        !usedIds.Contains(e.Id) &&
                        !e.IsDisabled &&
                        string.Equals(e.Clsid, verbClsid, StringComparison.OrdinalIgnoreCase));
                    if (clsidMsix is not null) return clsidMsix;

                    var clsidExt = shellExtensions.FirstOrDefault(e =>
                        !usedIds.Contains(e.Id) &&
                        !e.IsDisabled &&
                        string.Equals(e.Clsid, verbClsid, StringComparison.OrdinalIgnoreCase));
                    if (clsidExt is not null) return clsidExt;
                }
            }

            // Pass 2a: Exact alias / display-name match against MSIX & ShellExtension.
            if (label.Length > 0)
            {
                var exactMsixLabel = packagedCommands.FirstOrDefault(e =>
                    !usedIds.Contains(e.Id) &&
                    !e.IsDisabled &&
                    msixCaptions.TryGetValue(e.Id, out var c) && c.Contains(label));
                if (exactMsixLabel is not null) return exactMsixLabel;

                var exactExt = shellExtensions.FirstOrDefault(e =>
                    !usedIds.Contains(e.Id) &&
                    !e.IsDisabled &&
                    shellexCaptions.TryGetValue(e.Id, out var c) && c.Contains(label));
                if (exactExt is not null) return exactExt;
            }

            // Pass 3: ClassicVerb match by normalized display text (HKCU wins).
            if (label.Length > 0)
            {
                var candidates = classicVerbs
                    .Where(e => !usedIds.Contains(e.Id) &&
                        string.Equals(MenuTextNormalizer.NormalizeForMatch(e.DisplayName), label, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (candidates.Count > 0)
                {
                    return candidates.FirstOrDefault(c => c.Location?.Hive == Microsoft.Win32.RegistryHive.CurrentUser)
                        ?? candidates[0];
                }
            }

            // Pass 2b: Distinctive brand/handler token match against unmatched live rows
            // (also supports whitespace-collapsed match, e.g. "FileConverterExtension" vs "File Converter").
            if (label.Length >= 4 && !MenuTextNormalizer.IsExplorerInternalVerb(verb))
            {
                var compactLabel = label.Replace(" ", string.Empty);
                bool MatchesTokens(HashSet<string> toks) =>
                    toks.Any(t =>
                        label.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                        (compactLabel.Length >= 6 && t.Replace(" ", string.Empty).Contains(compactLabel, StringComparison.OrdinalIgnoreCase)));

                var tokenMsix = packagedCommands.FirstOrDefault(e =>
                    !usedIds.Contains(e.Id) &&
                    !e.IsDisabled &&
                    msixTokens.TryGetValue(e.Id, out var toks) &&
                    MatchesTokens(toks));
                if (tokenMsix is not null) return tokenMsix;

                var tokenExt = shellExtensions.FirstOrDefault(e =>
                    !usedIds.Contains(e.Id) &&
                    !e.IsDisabled &&
                    shellexTokens.TryGetValue(e.Id, out var toks) &&
                    MatchesTokens(toks));
                if (tokenExt is not null) return tokenExt;
            }

            return null;
        }

        // Walk normal live snapshot
        if (normalSnapshot is { Count: > 0 })
        {
            var idx = 0;
            foreach (var node in normalSnapshot)
            {
                if (node.IsSeparator)
                {
                    liveLinks.Add(new ReconciledPreviewLink(node, null, Array.Empty<ReconciledPreviewLink>()));
                    continue;
                }

                var label = MenuTextNormalizer.NormalizeForMatch(node.Text);
                var match = FindMatch(node);
                if (match is not null)
                {
                    usedIds.Add(match.Id);
                    if (node.Icon is not null) iconsById[match.Id] = node.Icon;
                    var enriched = ClassifyDeep(match, visibleInMenu: true, notInShellMenu: false, node.CanonicalVerb, node.HelpText);
                    ordered.Add(enriched);
                    liveLinks.Add(BuildChildLinks(node, match.Id, enriched.Children, iconsById));
                }
                else
                {
                    var builtInId = $"builtin:{scope.ScopeId}:{idx++}:{(node.CanonicalVerb ?? label).ToLowerInvariant()}";
                    if (node.Icon is not null) iconsById[builtInId] = node.Icon;
                    var rawLabel = StripShortcut(node.Text);
                    var builtIn = new MenuEntry
                    {
                        Id = builtInId,
                        Kind = MenuEntryKind.ExplorerBuiltIn,
                        DisplayName = label.Length > 0 ? label : rawLabel,
                        CleanDisplayName = label.Length > 0 ? label : rawLabel,
                        KeyName = node.CanonicalVerb ?? string.Empty,
                        CanonicalVerb = node.CanonicalVerb,
                        HelpText = node.HelpText,
                        IsVisibleInShellMenu = true,
                        NotInShellMenu = false,
                        SourceClassLabel = MenuTextNormalizer.IsExplorerInternalVerb(node.CanonicalVerb)
                            ? "Explorer 内建"
                            : "动态项",
                        Children = node.Children
                            .Where(c => !c.IsSeparator)
                            .Select((c, ci) => new MenuEntry
                            {
                                Id = $"{builtInId}:c{ci}",
                                Kind = MenuEntryKind.ExplorerBuiltIn,
                                DisplayName = MenuTextNormalizer.NormalizeForMatch(c.Text),
                                CleanDisplayName = MenuTextNormalizer.NormalizeForMatch(c.Text),
                                KeyName = c.CanonicalVerb ?? string.Empty,
                                CanonicalVerb = c.CanonicalVerb,
                                IsVisibleInShellMenu = true,
                                Origin = _classifier.Classify(new MenuEntry { Kind = MenuEntryKind.ExplorerBuiltIn }, scope.ScopeId),
                            })
                            .ToList(),
                    };
                    builtIn = builtIn.With(origin: _classifier.Classify(builtIn, scope.ScopeId));
                    ordered.Add(builtIn);
                    liveLinks.Add(new ReconciledPreviewLink(node, builtInId,
                        node.Children.Select(c => new ReconciledPreviewLink(c, null, Array.Empty<ReconciledPreviewLink>())).ToList()));
                }
            }
        }

        // Also match Shift-only entries from extendedSnapshot (do not duplicate already-matched rows).
        if (extendedSnapshot is { Count: > 0 })
        {
            foreach (var node in extendedSnapshot)
            {
                if (node.IsSeparator) continue;
                var match = FindMatch(node);
                if (match is null || usedIds.Contains(match.Id)) continue;
                usedIds.Add(match.Id);
                if (node.Icon is not null) iconsById[match.Id] = node.Icon;
                ordered.Add(ClassifyDeep(match, visibleInMenu: true, notInShellMenu: false, node.CanonicalVerb, node.HelpText));
            }
        }

        // Append EVERY remaining discovered entry so nothing is hidden from the user.
        var hasLiveSnapshot = normalSnapshot is { Count: > 0 };
        foreach (var verb in ClassicVerbScanner.SortByPosition(classicVerbs.Where(e => !usedIds.Contains(e.Id))))
        {
            ordered.Add(ClassifyDeep(verb, visibleInMenu: !hasLiveSnapshot && !verb.IsDisabled, notInShellMenu: hasLiveSnapshot));
        }
        foreach (var ext in shellExtensions.Where(e => !usedIds.Contains(e.Id)))
        {
            ordered.Add(ClassifyDeep(ext, visibleInMenu: !hasLiveSnapshot && !ext.IsDisabled, notInShellMenu: hasLiveSnapshot));
        }
        foreach (var pkg in packagedCommands.Where(e => !usedIds.Contains(e.Id)))
        {
            ordered.Add(ClassifyDeep(pkg, visibleInMenu: !hasLiveSnapshot && !pkg.IsDisabled, notInShellMenu: hasLiveSnapshot));
        }

        return new ReconciledMenuResult(ordered, iconsById, liveLinks);
    }

    private static void AddDistinctiveTokens(string? raw, HashSet<string> target)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        foreach (var part in raw.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = part.Trim();
            if (token.Length < 4) continue;
            if (GenericTokens.Contains(token)) continue;
            if (token.All(char.IsDigit)) continue;
            target.Add(token);
        }
    }

    private static ReconciledPreviewLink BuildChildLinks(
        ShellMenuSnapshotNode node,
        string entryId,
        IReadOnlyList<MenuEntry> children,
        Dictionary<string, ImageSource> iconsById)
    {
        var childLinks = new List<ReconciledPreviewLink>(node.Children.Count);
        foreach (var cn in node.Children)
        {
            if (cn.IsSeparator)
            {
                childLinks.Add(new ReconciledPreviewLink(cn, null, Array.Empty<ReconciledPreviewLink>()));
                continue;
            }
            var label = MenuTextNormalizer.NormalizeForMatch(cn.Text);
            var matchedChild = children.FirstOrDefault(c =>
                (!string.IsNullOrEmpty(cn.CanonicalVerb) && string.Equals(c.KeyName, cn.CanonicalVerb, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(MenuTextNormalizer.NormalizeForMatch(c.DisplayName), label, StringComparison.OrdinalIgnoreCase));
            if (matchedChild is not null && cn.Icon is not null)
                iconsById[matchedChild.Id] = cn.Icon;
            childLinks.Add(new ReconciledPreviewLink(cn, matchedChild?.Id ?? entryId, Array.Empty<ReconciledPreviewLink>()));
        }
        return new ReconciledPreviewLink(node, entryId, childLinks);
    }

    private static string StripShortcut(string text)
    {
        var tab = text.IndexOf('\t');
        return tab >= 0 ? text[..tab].TrimEnd() : text;
    }
}
