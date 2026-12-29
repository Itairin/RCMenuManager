using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Core.Management;
using RCMenuManager.Core.Scopes;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.Infrastructure.Storage;
using Xunit;

namespace RCMenuManager.Tests;

public sealed class CoreTests
{
    [Fact]
    public void ScopeResolver_AlwaysOrdersAllHkcuBeforeHklm_AndIncludesInheritedDesktopAndExtChains()
    {
        var scopes = new[]
        {
            ScopeDefinition.AllFiles,
            ScopeDefinition.Folder,
            ScopeDefinition.FolderBackground,
            ScopeDefinition.Desktop,
            ScopeDefinition.Drive,
            ScopeDefinition.AllFilesystemObjects,
            ScopeDefinition.ForExtension(".txt", "txtfile", "text"),
        };

        foreach (var scope in scopes)
        {
            var plan = ScopeResolver.BuildPlan(scope);
            var seenHklmShell = false;
            foreach (var p in plan.ShellPaths)
            {
                if (p.Location.Hive == RegistryHive.LocalMachine) seenHklmShell = true;
                else Assert.False(seenHklmShell, $"HKCU appeared after HKLM in {scope.ScopeId} shell paths");
            }

            var seenHklmExt = false;
            foreach (var p in plan.ShellExtPaths)
            {
                if (p.Location.Hive == RegistryHive.LocalMachine) seenHklmExt = true;
                else Assert.False(seenHklmExt, $"HKCU appeared after HKLM in {scope.ScopeId} shellex paths");
            }
        }

        var desktop = ScopeResolver.BuildPlan(ScopeDefinition.Desktop);
        Assert.Contains(desktop.ShellPaths, p => p.Location.SubKey.EndsWith(@"Directory\Background\shell", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(desktop.ShellExtPaths, p => p.Location.SubKey.EndsWith(@"Directory\Background\shellex\ContextMenuHandlers", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(@"Directory\Background", desktop.PackagedItemTypes);

        var txt = ScopeResolver.BuildPlan(ScopeDefinition.ForExtension(".txt", "txtfile", "text"));
        Assert.Contains(txt.ShellPaths, p => p.Location.SubKey.EndsWith(@"SystemFileAssociations\text\shell", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(txt.ShellExtPaths, p => p.Location.SubKey.EndsWith(@"SystemFileAssociations\text\shellex\ContextMenuHandlers", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(".txt", txt.PackagedItemTypes);
        Assert.Contains("*", txt.PackagedItemTypes);
    }

    [Fact]
    public void ClassicVerbScanner_DetectsShadowedLocations_VelocityHidden_AndExactNestedPaths()
    {
        var store = new InMemoryRegistryStore();
        // HKCU shadows HKLM for 'cmd'
        store.SetStringValue(RegistryHive.CurrentUser, @"Software\Classes\Directory\shell\cmd", string.Empty, "My CMD");
        store.SetStringValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Directory\shell\cmd", string.Empty, "System CMD");
        store.SetValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Directory\shell\123pan", "HideBasedOnVelocityId", 6527944, RegistryValueKind.DWord);
        store.SetStringValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Directory\shell\123pan", string.Empty, "自动备份该文件夹");
        // Nested shell child
        store.SetStringValue(RegistryHive.CurrentUser, @"Software\Classes\Directory\shell\Parent", string.Empty, "父菜单");
        store.SetStringValue(RegistryHive.CurrentUser, @"Software\Classes\Directory\shell\Parent\shell\Child", string.Empty, "子菜单");
        store.SetStringValue(RegistryHive.CurrentUser, @"Software\Classes\Directory\shell\Parent\shell\Child\command", string.Empty, "calc.exe");

        var scanner = new ClassicVerbScanner(store);
        var items = scanner.Scan(ScopeDefinition.Folder);

        var cmd = items.Single(i => i.KeyName == "cmd");
        Assert.Equal(RegistryHive.CurrentUser, cmd.Location!.Value.Hive);
        Assert.Single(cmd.ShadowedLocations);
        Assert.Equal(RegistryHive.LocalMachine, cmd.ShadowedLocations[0].Hive);

        var pan = items.Single(i => i.KeyName == "123pan");
        Assert.True(pan.IsDisabled);
        Assert.Equal(DisableMechanism.VelocityHidden, pan.DisableReason);

        var parent = items.Single(i => i.KeyName == "Parent");
        var child = Assert.Single(parent.Children);
        Assert.Equal(@"HKCU\Software\Classes\Directory\shell\Parent\shell\Child", child.Location!.Value.FullPath);
    }

    [Fact]
    public void ShellExtensionScanner_HandlesLeadingSpaces_GuidKeys_MinusBranch_AndBlockedList()
    {
        var store = new InMemoryRegistryStore();
        const string sgClsid = "{85212CFD-77ED-4ADD-8E24-A0A39E3DBFC3}";
        const string guidKeyClsid = "{596AB062-B4D2-4215-9F74-E9109B0A8153}";
        const string disabledClsid = "{AD392E40-428C-459F-961E-9B147782D099}";

        store.SetStringValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\*\shellex\ContextMenuHandlers\      sgshellext", string.Empty, sgClsid);
        store.SetStringValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\CLSID\" + sgClsid, string.Empty, "Sogou ShellExt");
        store.SetStringValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Directory\shellex\ContextMenuHandlers\" + guidKeyClsid, string.Empty, string.Empty);
        store.SetStringValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Directory\shellex\-ContextMenuHandlers\UltraISO", string.Empty, disabledClsid);
        store.SetStringValue(RegistryHive.CurrentUser, ShellExtensionScanner.BlockedSubKeyHkcu, sgClsid, "Blocked test");

        var scanner = new ShellExtensionScanner(store);
        var fileExts = scanner.Scan(ScopeDefinition.AllFiles);
        var sg = fileExts.Single(e => e.Clsid == sgClsid);
        Assert.Equal("      sgshellext", sg.KeyName);
        Assert.True(sg.IsBlockedInHkcu);
        Assert.True(sg.IsDisabled);
        Assert.Equal(DisableMechanism.BlockedClsidHkcu, sg.DisableReason);

        var dirExts = scanner.Scan(ScopeDefinition.Folder);
        var prevVer = dirExts.Single(e => e.Clsid == guidKeyClsid);
        Assert.Equal("还原以前的版本", prevVer.DisplayName);

        var ultra = dirExts.Single(e => e.Clsid == disabledClsid);
        Assert.True(ultra.IsPerScopeDisabled);
        Assert.True(ultra.IsDisabled);
        Assert.Equal(DisableMechanism.PerScopeRenamed, ultra.DisableReason);
    }

    [Fact]
    public void PackagedAppScanner_ParsesMsixManifestAndReflectsBlockedStatus()
    {
        var store = new InMemoryRegistryStore();
        const string termClsid = "{9F156763-7844-4DC4-B2B1-901F640F5155}";
        store.SetStringValue(RegistryHive.CurrentUser, ShellExtensionScanner.BlockedSubKeyHkcu, termClsid, "hidden");

        var xml = """
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                 xmlns:desktop4="http://schemas.microsoft.com/appx/manifest/desktop/windows10/4"
                 xmlns:desktop5="http://schemas.microsoft.com/appx/manifest/desktop/windows10/5">
          <Identity Name="Microsoft.WindowsTerminal" />
          <Properties><DisplayName>Windows Terminal</DisplayName></Properties>
          <Applications>
            <Application>
              <Extensions>
                <desktop4:Extension Category="windows.fileExplorerContextMenus">
                  <desktop4:FileExplorerContextMenus>
                    <desktop5:ItemType Type="Directory\Background">
                      <desktop5:Verb Id="OpenTerminalHere" Clsid="9f156763-7844-4dc4-b2b1-901f640f5155" />
                    </desktop5:ItemType>
                  </desktop4:FileExplorerContextMenus>
                </desktop4:Extension>
              </Extensions>
            </Application>
          </Applications>
        </Package>
        """;

        var shellex = new ShellExtensionScanner(store);
        var pkg = new PackagedAppScanner(store, shellex);
        var items = pkg.ParseManifestForTest(xml, "Microsoft.WindowsTerminal_1.0_x64__8wekyb3d8bbwe", @"C:\Apps\AppxManifest.xml", ScopeDefinition.Desktop);

        var term = Assert.Single(items);
        Assert.Equal(MenuEntryKind.PackagedCommand, term.Kind);
        Assert.Equal(termClsid, term.Clsid);
        Assert.True(term.IsBlockedInHkcu);
        Assert.True(term.IsDisabled);
    }

    [Fact]
    public void MenuReconciler_MatchesCanonicalVerbOverDuplicateDisplayNames()
    {
        var store = new InMemoryRegistryStore();
        var classifier = new EntryOriginClassifier(store);
        var reconciler = new MenuReconciler(classifier);

        var v1 = new MenuEntry
        {
            Id = "verb:1",
            Kind = MenuEntryKind.ClassicVerb,
            KeyName = "encrypt-bde",
            DisplayName = "启用 BitLocker",
            CleanDisplayName = "启用 BitLocker",
            Location = new RegistryLocation(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Drive\shell\encrypt-bde"),
        };
        var v2 = new MenuEntry
        {
            Id = "verb:2",
            Kind = MenuEntryKind.ClassicVerb,
            KeyName = "encrypt-bde-elev",
            DisplayName = "启用 BitLocker",
            CleanDisplayName = "启用 BitLocker",
            Location = new RegistryLocation(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Drive\shell\encrypt-bde-elev"),
        };

        var snap = new[]
        {
            new ShellMenuSnapshotNode { Text = "启用 BitLocker", CanonicalVerb = "encrypt-bde-elev" },
        };

        var res = reconciler.Reconcile(ScopeDefinition.Drive, new[] { v1, v2 }, Array.Empty<MenuEntry>(), Array.Empty<MenuEntry>(), snap, null);
        Assert.Equal("verb:2", res.LiveLinks[0].EntryId);
        Assert.True(res.AllEntries.Single(e => e.Id == "verb:2").IsVisibleInShellMenu);
        Assert.True(res.AllEntries.Single(e => e.Id == "verb:1").NotInShellMenu);
    }

    [Fact]
    public void MenuMutationService_DisableSetsBothFlags_EnableFlipsVelocity_PerScopeAndBlockWork()
    {
        var tempDir = Directory.CreateTempSubdirectory("rcm-mut-").FullName;
        try
        {
            var store = new InMemoryRegistryStore();
            var backup = new BackupManager(store, tempDir);
            var audit = new AuditLogStore(Path.Combine(tempDir, "ops.log"));
            var tx = new WriteTransactionService(store, backup, audit, () => true, () => { });
            var mut = new MenuMutationService(tx, store);

            // Disable writes BOTH flags; Enable clears both and flips HideBasedOnVelocityId -> ShowBasedOnVelocityId
            var verbLoc = new RegistryLocation(RegistryHive.LocalMachine, @"SOFTWARE\Classes\Directory\shell\cmd");
            store.SetValue(verbLoc.Hive, verbLoc.SubKey, "HideBasedOnVelocityId", 6527944, RegistryValueKind.DWord);
            mut.DisableClassicVerb(verbLoc, "Folder", "cmd");
            Assert.True(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "LegacyDisable"));
            Assert.True(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "ProgrammaticAccessOnly"));

            mut.EnableClassicVerb(verbLoc, "Folder", "cmd");
            Assert.False(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "LegacyDisable"));
            Assert.False(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "ProgrammaticAccessOnly"));
            Assert.False(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "HideBasedOnVelocityId"));
            Assert.Equal(6527944, store.GetValue(verbLoc.Hive, verbLoc.SubKey, "ShowBasedOnVelocityId"));

            // Per-scope shellex toggle preserves leading spaces!
            var extLoc = new RegistryLocation(RegistryHive.LocalMachine, @"SOFTWARE\Classes\*\shellex\ContextMenuHandlers\      sgshellext");
            store.SetStringValue(extLoc.Hive, extLoc.SubKey, string.Empty, "{85212CFD-77ED-4ADD-8E24-A0A39E3DBFC3}");
            mut.ToggleShellExtensionPerScope(extLoc, "AllFiles", "      sgshellext");
            Assert.False(store.KeyExists(extLoc.Hive, extLoc.SubKey));
            Assert.True(store.KeyExists(extLoc.Hive, @"SOFTWARE\Classes\*\shellex\-ContextMenuHandlers\      sgshellext"));

            // Win11MenuManager uses REAL Shell Extensions\Blocked
            var shellex = new ShellExtensionScanner(store);
            var pkg = new PackagedAppScanner(store, shellex);
            var win11 = new Win11MenuManager(store, tx, shellex, pkg, mut);
            win11.BlockClsid("{9F156763-7844-4DC4-B2B1-901F640F5155}", "Terminal", RegistryHive.CurrentUser);
            Assert.Single(win11.GetBlockedList());
            Assert.True(store.ValueExists(RegistryHive.CurrentUser, ShellExtensionScanner.BlockedSubKeyHkcu, "{9F156763-7844-4DC4-B2B1-901F640F5155}"));

            // Toggle Win11 modern/classic menu
            Assert.True(win11.IsModernMenuEnabled);
            win11.SetModernMenuEnabled(false);
            Assert.False(win11.IsModernMenuEnabled);
            win11.SetModernMenuEnabled(true);
            Assert.True(win11.IsModernMenuEnabled);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PresetManager_EmbeddedCatalogLoadsAndHasNoHardcodedDriveLetters()
    {
        var presets = PresetManager.ReadEmbeddedDefault();
        Assert.True(presets.Count >= 30);
        foreach (var p in presets)
        {
            Assert.DoesNotMatch(@"^[A-Za-z]:\\", p.Command.TrimStart('"'));
        }
    }

    [Fact]
    public void ShellNewScanner_FindsActiveDisabledAndNestedProgIdTemplates()
    {
        var store = new InMemoryRegistryStore();
        store.SetStringValue(RegistryHive.CurrentUser, @"Software\Classes\.md\ShellNew", "NullFile", string.Empty);
        store.SetStringValue(RegistryHive.CurrentUser, @"Software\Classes\.md\ShellNew", "ItemName", "Markdown 文档");
        store.SetStringValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\.xyz\-ShellNew", "NullFile", string.Empty);
        store.SetStringValue(RegistryHive.LocalMachine, @"SOFTWARE\Classes\.docx\Word.Document.12\ShellNew", "FileName", "winword.docx");

        var scanner = new ShellNewScanner(store);
        var items = scanner.Scan();
        Assert.Contains(items, i => i.KeyName == ".md" && !i.IsDisabled);
        Assert.Contains(items, i => i.KeyName == ".xyz" && i.IsDisabled);
        Assert.Contains(items, i => i.KeyName == ".docx" && !i.IsDisabled && i.ShellNewType == "FileName");
    }

    [Fact]
    public void MenuReconciler_MatchesDirectClsidFromGcsVerbW_AndCompactToken()
    {
        var store = new InMemoryRegistryStore();
        var classifier = new EntryOriginClassifier(store);
        var reconciler = new MenuReconciler(classifier);

        const string paintClsid = "{2430F218-B743-4FD6-97BF-5C76541B4AE9}";
        var pkg = new MenuEntry
        {
            Id = "msix:paint",
            Kind = MenuEntryKind.PackagedCommand,
            KeyName = "EditInPaint",
            DisplayName = "使用画图编辑",
            CleanDisplayName = "使用画图编辑",
            Clsid = paintClsid,
        };
        var ext = new MenuEntry
        {
            Id = "ext:fc",
            Kind = MenuEntryKind.ShellExtension,
            KeyName = "FileConverterExtension",
            DisplayName = "FileConverterExtension",
            CleanDisplayName = "FileConverterExtension",
            Clsid = "{11111111-1111-1111-1111-111111111111}",
        };

        var snap = new[]
        {
            new ShellMenuSnapshotNode { Text = "使用 Microsoft 画图进行编辑", CanonicalVerb = paintClsid },
            new ShellMenuSnapshotNode { Text = "File Converter", CanonicalVerb = null },
        };

        var res = reconciler.Reconcile(
            ScopeDefinition.ForExtension(".png", "pngfile", "image"),
            Array.Empty<MenuEntry>(),
            new[] { ext },
            new[] { pkg },
            snap,
            null);

        Assert.Equal("msix:paint", res.LiveLinks[0].EntryId);
        Assert.Equal("ext:fc", res.LiveLinks[1].EntryId);
    }
}
