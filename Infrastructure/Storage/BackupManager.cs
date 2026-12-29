using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;

namespace RCMenuManager.Infrastructure.Storage;

public interface IBackupManager
{
    string? Export(RegistryLocation location, string scopeId, string keyName);
    IReadOnlyList<BackupEntry> List(IReadOnlyList<AuditRecord>? auditRecords = null);
    void Import(string filePath, bool cleanTargetRoot = true, bool allowAclTakeover = false);
    void Delete(string filePath);
}

/// <summary>
/// Manages .reg backup snapshots using pure C# <see cref="RegFileCodec"/> (zero
/// external <c>reg.exe</c> dependency). Missing keys return null (create semantic).
/// Same-second collisions are prevented by a 3-digit sequence counter.
/// </summary>
public sealed class BackupManager : IBackupManager
{
    private readonly IRegistryStore _store;
    private readonly string _backupDir;

    public BackupManager(IRegistryStore store, string? backupDir = null)
    {
        _store = store;
        _backupDir = string.IsNullOrWhiteSpace(backupDir) ? DefaultBackupDir() : backupDir;
        Directory.CreateDirectory(_backupDir);
    }

    public static string DefaultBackupDir() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RCMenuManager", "backups");

    public string BackupDirectory => _backupDir;

    public string? Export(RegistryLocation location, string scopeId, string keyName)
    {
        if (!_store.KeyExists(location.Hive, location.SubKey))
            return null;

        Directory.CreateDirectory(_backupDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var filePath = AllocateUniquePath(stamp, scopeId, keyName);
        RegFileCodec.ExportSubTree(_store, location, filePath);
        if (!File.Exists(filePath))
            throw new InvalidOperationException($"备份文件未生成：{filePath}");
        return filePath;
    }

    public IReadOnlyList<BackupEntry> List(IReadOnlyList<AuditRecord>? auditRecords = null)
    {
        if (!Directory.Exists(_backupDir)) return Array.Empty<BackupEntry>();

        var byPath = new Dictionary<string, RegistryLocation>(StringComparer.OrdinalIgnoreCase);
        if (auditRecords is not null)
        {
            foreach (var r in auditRecords)
            {
                if (!string.IsNullOrEmpty(r.BackupPath))
                    byPath[r.BackupPath] = r.Location;
            }
        }

        var list = new List<BackupEntry>();
        foreach (var file in Directory.EnumerateFiles(_backupDir, "*.reg"))
        {
            try
            {
                var fi = new FileInfo(file);
                var (ts, scope, keyName) = ParseFileName(fi.Name, fi.LastWriteTime);
                RegistryLocation? loc = byPath.TryGetValue(file, out var logged)
                    ? logged
                    : RegFileCodec.ReadPrimaryLocation(file);
                list.Add(new BackupEntry(file, fi.Name, ts, scope, keyName, fi.Length, loc));
            }
            catch
            {
                // Ignore unreadable files.
            }
        }

        list.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
        return list;
    }

    public void Import(string filePath, bool cleanTargetRoot = true, bool allowAclTakeover = false) =>
        RegFileCodec.ImportFile(_store, filePath, cleanTargetRoot, allowAclTakeover);

    public void Delete(string filePath)
    {
        if (File.Exists(filePath)) File.Delete(filePath);
    }

    private string AllocateUniquePath(string stamp, string scopeId, string keyName)
    {
        var scopePart = Sanitize(scopeId);
        var keyPart = Sanitize(keyName);
        for (var seq = 0; seq < 1000; seq++)
        {
            var candidate = Path.Combine(_backupDir, $"{stamp}-{seq:D3}-{scopePart}-{keyPart}.reg");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(_backupDir, $"{stamp}-{Guid.NewGuid():N}-{scopePart}-{keyPart}.reg");
    }

    private static (DateTime ts, string scope, string keyName) ParseFileName(string fileName, DateTime fallbackTime)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var parts = stem.Split('-', 5);
        // New format: yyyyMMdd-HHmmss-seq-scope-key
        if (parts.Length >= 5 &&
            DateTime.TryParseExact(parts[0] + parts[1], "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var tsNew) &&
            parts[2].Length == 3 && int.TryParse(parts[2], out _))
        {
            return (tsNew, parts[3], parts[4]);
        }
        // Legacy format: yyyyMMdd-HHmmss-scope-key
        if (parts.Length >= 4 &&
            DateTime.TryParseExact(parts[0] + parts[1], "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var tsOld))
        {
            var rest = stem[(parts[0].Length + parts[1].Length + 2)..];
            var dash = rest.IndexOf('-');
            return dash > 0 ? (tsOld, rest[..dash], rest[(dash + 1)..]) : (tsOld, rest, string.Empty);
        }
        return (fallbackTime, "unknown", stem);
    }

    private static string Sanitize(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "item";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw)
            sb.Append(Array.IndexOf(invalid, c) >= 0 || c == '-' ? '_' : c);
        return sb.Length > 40 ? sb.ToString(0, 40) : sb.ToString();
    }
}
