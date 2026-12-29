using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Core.Management;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Platform;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.Infrastructure.Storage;
using Xunit;

namespace RCMenuManager.Tests;

public sealed class IntegrationTests
{
    [Fact]
    public void RealRegistryContract_Win32Store_RegFileCodec_And_MutationService_EndToEnd()
    {
        var tempDir = Directory.CreateTempSubdirectory("rcm-real-").FullName;
        var rootSubKey = $@"Software\RCMenuManager_ContractTest_{Guid.NewGuid():N}";
        var rootLoc = new RegistryLocation(RegistryHive.CurrentUser, rootSubKey);
        var store = new Win32RegistryStore(UacService.IsAdministrator);
        try
        {
            var backup = new BackupManager(store, tempDir);
            var audit = new AuditLogStore(Path.Combine(tempDir, "ops.log"));
            var tx = new WriteTransactionService(store, backup, audit, () => true, () => { });
            var mut = new MenuMutationService(tx, store);

            var draft = new VerbDraft
            {
                VerbName = "ProbeVerb",
                DisplayName = "测试菜单项",
                Command = @"%SystemRoot%\notepad.exe ""%1""",
                UseExpandStringCommand = true,
                IsExtended = true,
                Position = "Top",
            };
            mut.CreateRootVerb(rootLoc, "AllFiles", draft);
            var verbLoc = rootLoc.Child("ProbeVerb");
            Assert.True(store.KeyExists(verbLoc.Hive, verbLoc.SubKey));
            Assert.Equal("测试菜单项", store.GetStringValue(verbLoc.Hive, verbLoc.SubKey, string.Empty));
            Assert.Equal(RegistryValueKind.ExpandString, store.GetValueKind(verbLoc.Hive, verbLoc.SubKey + @"\command", string.Empty));

            // Disable -> snapshot -> edit -> restore!
            mut.DisableClassicVerb(verbLoc, "AllFiles", "ProbeVerb");
            Assert.True(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "LegacyDisable"));
            Assert.True(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "ProgrammaticAccessOnly"));

            var disabledBackup = backup.Export(verbLoc, "AllFiles", "ProbeVerb");
            Assert.NotNull(disabledBackup);

            mut.EnableClassicVerb(verbLoc, "AllFiles", "ProbeVerb");
            Assert.False(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "LegacyDisable"));

            // Restore disabled snapshot
            var rec = new BackupEntry(disabledBackup!, Path.GetFileName(disabledBackup!), DateTime.Now, "AllFiles", "ProbeVerb", 100, verbLoc);
            tx.RestoreBackup(rec, "AllFiles");
            Assert.True(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "LegacyDisable"));
            Assert.True(store.ValueExists(verbLoc.Hive, verbLoc.SubKey, "ProgrammaticAccessOnly"));
        }
        finally
        {
            store.DeleteSubKeyTree(rootLoc.Hive, rootLoc.SubKey);
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [SkippableFact]
    public void LiveShellMenu_And_RealMachineScopeAudit_DiscoverAllSources()
    {
        Skip.IfNot(ShellEnvironment.HasInteractiveDesktop, "需要交互式桌面会话");

        var store = new Win32RegistryStore(UacService.IsAdministrator);
        var verbScanner = new ClassicVerbScanner(store);
        var shellexScanner = new ShellExtensionScanner(store);
        var pkgScanner = new PackagedAppScanner(store, shellexScanner);
        var shellNew = new ShellNewScanner(store);
        var sendTo = new SendToScanner();
        var classifier = new EntryOriginClassifier(store);
        var reconciler = new MenuReconciler(classifier, ShellMenuInspector.Instance);

        // Desktop: must include both DesktopBackground AND inherited Directory\Background!
        var desktopVerbs = verbScanner.Scan(ScopeDefinition.Desktop);
        Assert.Contains(desktopVerbs, v => v.SourceClassLabel == "DesktopBackground");
        Assert.Contains(desktopVerbs, v => v.SourceClassLabel == @"Directory\Background");
        var desktopLive = ShellMenuInspector.Instance.TryReadMenu(ScopeDefinition.Desktop, false);
        Assert.NotNull(desktopLive);
        Assert.True(desktopLive!.Count > 0);
        var desktopMerged = reconciler.Reconcile(
            ScopeDefinition.Desktop,
            desktopVerbs,
            shellexScanner.Scan(ScopeDefinition.Desktop),
            pkgScanner.Scan(ScopeDefinition.Desktop),
            desktopLive,
            null);
        Assert.True(desktopMerged.AllEntries.Count >= desktopVerbs.Count);

        // Folder: must include classic + shellex + live menu
        var folderLive = ShellMenuInspector.Instance.TryReadMenu(ScopeDefinition.Folder, false);
        Assert.NotNull(folderLive);
        Assert.True(folderLive!.Count > 0);

        // Drive: live menu works
        var driveLive = ShellMenuInspector.Instance.TryReadMenu(ScopeDefinition.Drive, false);
        Assert.NotNull(driveLive);
        Assert.True(driveLive!.Count > 0);

        // ShellNew & SendTo: real entries discovered
        Assert.NotEmpty(shellNew.Scan());
        Assert.NotEmpty(sendTo.Scan());
    }
}
