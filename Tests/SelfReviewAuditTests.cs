using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Platform;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.UI.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace RCMenuManager.Tests;

public sealed class SelfReviewAuditTests
{
    private readonly ITestOutputHelper _output;

    public SelfReviewAuditTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [SkippableFact]
    public void RealMachineAudit_AllScopesReportCountsAndUnmatchedRows()
    {
        Skip.IfNot(ShellEnvironment.HasInteractiveDesktop, "需要交互式桌面会话");

        var store = new Win32RegistryStore(UacService.IsAdministrator);
        var drop = new FileDropAnalyzer(store);
        var verbScanner = new ClassicVerbScanner(store);
        var shellexScanner = new ShellExtensionScanner(store);
        var pkgScanner = new PackagedAppScanner(store, shellexScanner);
        var shellNew = new ShellNewScanner(store);
        var sendTo = new SendToScanner();
        var classifier = new EntryOriginClassifier(store);
        var reconciler = new MenuReconciler(classifier, ShellMenuInspector.Instance);

        var scopes = new[]
        {
            ScopeDefinition.AllFiles,
            ScopeDefinition.Folder,
            ScopeDefinition.FolderBackground,
            ScopeDefinition.Desktop,
            ScopeDefinition.Drive,
            ScopeDefinition.AllFilesystemObjects,
            drop.BuildScopeForExtension(".txt"),
            drop.BuildScopeForExtension(".pdf"),
            drop.BuildScopeForExtension(".png"),
        };

        var report = new StringBuilder();
        foreach (var scope in scopes)
        {
            var verbs = verbScanner.Scan(scope);
            var exts = shellexScanner.Scan(scope);
            var pkgs = pkgScanner.Scan(scope);
            var live = ShellMenuInspector.Instance.TryReadMenu(scope, false);
            var extLive = ShellMenuInspector.Instance.TryReadMenu(scope, true);
            var merged = reconciler.Reconcile(scope, verbs, exts, pkgs, live, extLive);

            var builtIns = merged.AllEntries.Where(e => e.Kind == MenuEntryKind.ExplorerBuiltIn).ToList();
            var matchedVerbs = merged.AllEntries.Count(e => e.Kind == MenuEntryKind.ClassicVerb && e.IsVisibleInShellMenu);
            var matchedExts = merged.AllEntries.Count(e => e.Kind == MenuEntryKind.ShellExtension && e.IsVisibleInShellMenu);
            var matchedPkgs = merged.AllEntries.Count(e => e.Kind == MenuEntryKind.PackagedCommand && e.IsVisibleInShellMenu);
            var hiddenDisabled = merged.AllEntries.Count(e => e.IsDisabled);
            var gcsCount = live?.Count(n => !n.IsSeparator && !string.IsNullOrEmpty(n.CanonicalVerb)) ?? 0;
            var liveNonSep = live?.Count(n => !n.IsSeparator) ?? 0;

            report.AppendLine($"[{scope.ScopeId}] ({scope.DisplayName})");
            report.AppendLine($"  Verbs={verbs.Count} (live={matchedVerbs}), ShellEx={exts.Count} (live={matchedExts}), MSIX={pkgs.Count} (live={matchedPkgs}), Disabled={hiddenDisabled}, Total={merged.AllEntries.Count}");
            report.AppendLine($"  Live={liveNonSep} (GCS_VERBW={gcsCount}), UnmatchedBuiltIn={builtIns.Count}");
            foreach (var b in builtIns)
                report.AppendLine($"    UNMATCHED: \"{b.DisplayName}\" verb=\"{b.CanonicalVerb}\"");
            if (pkgs.Count > 0)
                report.AppendLine($"  MSIX items: {string.Join(", ", pkgs.Select(p => $"{p.DisplayName}[{p.KeyName}]"))}");
        }

        var sn = shellNew.Scan();
        var st = sendTo.Scan();
        report.AppendLine($"[ShellNew] Total={sn.Count} (Disabled={sn.Count(x => x.IsDisabled)})");
        report.AppendLine($"[SendTo]   Total={st.Count} (Disabled={st.Count(x => x.IsDisabled)})");

        _output.WriteLine(report.ToString());
        Assert.NotEmpty(sn);
        Assert.NotEmpty(st);
    }

    [Fact]
    public void XamlBindings_VerifyTopLevelAndInspectorPathsExistOnViewModels()
    {
        var filesToRootType = new Dictionary<string, Type>
        {
            [@"UI\Views\MainWindow.xaml"] = typeof(MainShellViewModel),
            [@"UI\Views\Controls\TopToolbar.xaml"] = typeof(MainShellViewModel),
            [@"UI\Views\Controls\MenuListPane.xaml"] = typeof(MainShellViewModel),
            [@"UI\Views\Controls\MenuPreviewPane.xaml"] = typeof(MainShellViewModel),
            [@"UI\Views\Controls\EntryInspectorPane.xaml"] = typeof(MainShellViewModel),
        };

        var rootDir = FindRepoRoot();
        var bindingRegex = new Regex(@"\{Binding\s+([A-Za-z0-9_\.]+)", RegexOptions.Compiled);
        var errors = new List<string>();

        foreach (var (relPath, rootType) in filesToRootType)
        {
            var full = System.IO.Path.Combine(rootDir, relPath);
            var text = System.IO.File.ReadAllText(full);
            foreach (Match m in bindingRegex.Matches(text))
            {
                var path = m.Groups[1].Value;
                if (path is "Path" or "RelativeSource" or "ElementName" or "Converter" or "Mode" or "UpdateSourceTrigger" or "FallbackValue")
                    continue;
                // Skip item-template leaf bindings checked separately below.
                if (relPath.EndsWith("MenuListPane.xaml") &&
                    path is "Icon" or "CleanDisplayName" or "SecondaryLabel" or "OriginBadge" or "OriginDetail" or "HasOriginBadge" or "IsNameInferred" or "StatusBadgeText" or "HasStatusBadge" or "FlagsText" or "RowOpacity" or "IsSelected" or "Children")
                {
                    AssertPropertyPath(typeof(MenuEntryNodeViewModel), path, relPath, errors);
                    continue;
                }
                if (relPath.EndsWith("EntryInspectorPane.xaml") &&
                    path is "DisplayName" or "KindText" or "EditableValue" or "DataContext.SaveRawValueCommand" or "DataContext.DeleteRawValueCommand")
                {
                    if (path.StartsWith("DataContext."))
                        AssertPropertyPath(rootType, path["DataContext.".Length..], relPath, errors);
                    else
                        AssertPropertyPath(typeof(RawValueRowViewModel), path, relPath, errors);
                    continue;
                }

                AssertPropertyPath(rootType, path, relPath, errors);
            }
        }

        Assert.True(errors.Count == 0, "Broken XAML bindings found:\n" + string.Join("\n", errors));
    }

    private static void AssertPropertyPath(Type rootType, string path, string file, List<string> errors)
    {
        var cur = rootType;
        foreach (var part in path.Split('.'))
        {
            var prop = cur.GetProperty(part, BindingFlags.Public | BindingFlags.Instance);
            if (prop is null)
            {
                errors.Add($"{file}: '{path}' failed at '{part}' on {cur.Name}");
                return;
            }
            cur = prop.PropertyType;
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "RCMenuManager.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Cannot locate repo root");
    }
}
