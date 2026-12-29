using System;
using System.IO;
using System.Text;
using Microsoft.Win32;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Storage;
using Xunit;

namespace RCMenuManager.Tests;

public sealed class InfrastructureTests
{
    [Fact]
    public void RegistryLocation_NormalizesHkcrAndPreservesWhitespace()
    {
        var parsed = RegistryLocation.Parse(@"HKEY_CLASSES_ROOT\*\shellex\ContextMenuHandlers\      sgshellext");
        Assert.Equal(RegistryHive.ClassesRoot, parsed.Hive);
        Assert.Equal(RegistryHive.LocalMachine, parsed.WriteHive);
        Assert.Equal(@"SOFTWARE\Classes\*\shellex\ContextMenuHandlers\      sgshellext", parsed.WriteSubKey);
        Assert.Equal("      sgshellext", parsed.LeafName);
        Assert.False(RegistryLocation.TryParse(@"BAD_HIVE\Foo", out _));
    }

    [Fact]
    public void RegFileCodec_RoundTripsAllValueKindsAndUnicode()
    {
        var tempDir = Directory.CreateTempSubdirectory("rcm-regcodec-").FullName;
        var regFile = Path.Combine(tempDir, "export.reg");
        try
        {
            var src = new InMemoryRegistryStore();
            var root = new RegistryLocation(RegistryHive.CurrentUser, @"Software\Classes\*\shell\MyTool");
            src.SetValue(root.Hive, root.SubKey, string.Empty, "中文\"引用\" \\ 路径", RegistryValueKind.String);
            src.SetValue(root.Hive, root.SubKey, "Expand", @"%ProgramFiles%\App\run.exe", RegistryValueKind.ExpandString);
            src.SetValue(root.Hive, root.SubKey, "Flags", unchecked((int)0x80000001u), RegistryValueKind.DWord);
            src.SetValue(root.Hive, root.SubKey, "BigNum", 0x0102030405060708L, RegistryValueKind.QWord);
            src.SetValue(root.Hive, root.SubKey, "Raw", new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, RegistryValueKind.Binary);
            src.SetValue(root.Hive, root.SubKey, "Multi", new[] { "alpha", "中文行", "gamma" }, RegistryValueKind.MultiString);
            src.SetValue(root.Hive, root.SubKey + @"\command", string.Empty, "\"C:\\app.exe\" \"%1\"", RegistryValueKind.String);

            RegFileCodec.ExportSubTree(src, root, regFile);
            Assert.Equal(root, RegFileCodec.ReadPrimaryLocation(regFile));

            // Import into a dirty store with extra post-snapshot key/value.
            var dst = new InMemoryRegistryStore();
            dst.SetStringValue(root.Hive, root.SubKey, "StaleValue", "should-be-removed");
            dst.SetStringValue(root.Hive, root.SubKey + @"\StaleChild", string.Empty, "gone");

            RegFileCodec.ImportFile(dst, regFile, cleanTargetRoot: true);

            Assert.Equal("中文\"引用\" \\ 路径", dst.GetStringValue(root.Hive, root.SubKey, string.Empty));
            Assert.Equal(@"%ProgramFiles%\App\run.exe", dst.GetStringValue(root.Hive, root.SubKey, "Expand"));
            Assert.Equal(RegistryValueKind.ExpandString, dst.GetValueKind(root.Hive, root.SubKey, "Expand"));
            Assert.Equal(unchecked((int)0x80000001u), dst.GetValue(root.Hive, root.SubKey, "Flags"));
            Assert.Equal(0x0102030405060708L, dst.GetValue(root.Hive, root.SubKey, "BigNum"));
            Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, dst.GetValue(root.Hive, root.SubKey, "Raw"));
            Assert.Equal(new[] { "alpha", "中文行", "gamma" }, dst.GetValue(root.Hive, root.SubKey, "Multi"));
            Assert.Equal("\"C:\\app.exe\" \"%1\"", dst.GetStringValue(root.Hive, root.SubKey + @"\command", string.Empty));
            Assert.False(dst.ValueExists(root.Hive, root.SubKey, "StaleValue"));
            Assert.False(dst.KeyExists(root.Hive, root.SubKey + @"\StaleChild"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RegFileCodec_ReadsUtf8AndSupportsDeletionMarkers()
    {
        var tempDir = Directory.CreateTempSubdirectory("rcm-regdel-").FullName;
        var regFile = Path.Combine(tempDir, "del.reg");
        try
        {
            var store = new InMemoryRegistryStore();
            store.SetStringValue(RegistryHive.CurrentUser, @"Software\Test\Keep", "A", "1");
            store.SetStringValue(RegistryHive.CurrentUser, @"Software\Test\Keep", "DropMe", "bye");
            store.SetStringValue(RegistryHive.CurrentUser, @"Software\Test\RemoveKey", string.Empty, "x");

            File.WriteAllText(regFile,
                "Windows Registry Editor Version 5.00\r\n" +
                "[HKEY_CURRENT_USER\\Software\\Test\\Keep]\r\n" +
                "\"DropMe\"=-\r\n" +
                "[-HKEY_CURRENT_USER\\Software\\Test\\RemoveKey]\r\n",
                Encoding.UTF8);

            RegFileCodec.ImportFile(store, regFile, cleanTargetRoot: false);

            Assert.Equal("1", store.GetStringValue(RegistryHive.CurrentUser, @"Software\Test\Keep", "A"));
            Assert.False(store.ValueExists(RegistryHive.CurrentUser, @"Software\Test\Keep", "DropMe"));
            Assert.False(store.KeyExists(RegistryHive.CurrentUser, @"Software\Test\RemoveKey"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BackupManager_ReturnsNullForMissingKeyAndGeneratesUniqueSameSecondNames()
    {
        var tempDir = Directory.CreateTempSubdirectory("rcm-bkp-").FullName;
        try
        {
            var store = new InMemoryRegistryStore();
            var mgr = new BackupManager(store, tempDir);
            var missing = new RegistryLocation(RegistryHive.CurrentUser, @"Software\Classes\*\shell\NewOne");
            Assert.Null(mgr.Export(missing, "AllFiles", "NewOne"));

            store.SetStringValue(missing.Hive, missing.SubKey, string.Empty, "My Tool");
            var f1 = mgr.Export(missing, "AllFiles", "NewOne");
            var f2 = mgr.Export(missing, "AllFiles", "NewOne");
            Assert.NotNull(f1);
            Assert.NotNull(f2);
            Assert.NotEqual(f1, f2);
            Assert.Equal(2, mgr.List().Count);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AuditLogStore_RotatesAndReadsAcrossGenerations()
    {
        var tempDir = Directory.CreateTempSubdirectory("rcm-audit-").FullName;
        var logPath = Path.Combine(tempDir, "ops.log");
        try
        {
            var store = new AuditLogStore(logPath, maxBytes: 450);
            for (var i = 0; i < 12; i++)
            {
                store.Append(new AuditRecord(
                    DateTime.UtcNow.AddSeconds(i), "AllFiles", $"verb{i}", "SaveVerb",
                    RegistryHive.CurrentUser, $@"Software\Classes\*\shell\verb{i}", null, true, null));
            }
            Assert.True(File.Exists(logPath + ".1"), "Expected rotated .1 log file");
            Assert.True(File.Exists(logPath + ".2"), "Expected rotated .2 log file");
            var all = store.ReadAll();
            Assert.True(all.Count >= 3);
            Assert.Equal("verb11", all[0].KeyName);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PendingElevationStore_RespectsExpiry()
    {
        var tempDir = Directory.CreateTempSubdirectory("rcm-pend-").FullName;
        var path = Path.Combine(tempDir, "pending.json");
        try
        {
            var store = new PendingElevationStore(path);
            store.Save(new PendingElevationAction
            {
                Kind = PendingActionKinds.DeleteVerb,
                Hive = RegistryHive.LocalMachine,
                SubKey = @"SOFTWARE\Classes\*\shell\Foo",
                KeyName = "Foo",
            });
            Assert.NotNull(store.Peek(DateTime.UtcNow.AddMinutes(5)));
            Assert.Null(store.Peek(DateTime.UtcNow.AddMinutes(11)));
            store.Clear();
            Assert.Null(store.Peek());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsStore_ClampsWindowBoundsIntoWorkArea()
    {
        var s = new AppSettings { WindowLeft = 9000, WindowTop = -500, WindowWidth = 2400, WindowHeight = 1600 };
        var (left, top, width, height) = SettingsStore.ClampBounds(s, 0, 0, 1920, 1080);
        Assert.Equal(1920, width);
        Assert.Equal(1080, height);
        Assert.Equal(0, left);
        Assert.Equal(0, top);
    }
}
