using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using RCMenuManager.Domain;

namespace RCMenuManager.Infrastructure.Storage;

public interface IAuditLogStore
{
    void Append(AuditRecord record);
    IReadOnlyList<AuditRecord> ReadAll();
}

/// <summary>
/// JSONL audit trail with 5 MB rotation (keeping 2 historical generations).
/// Tolerates cross-process I/O contention so an audit write never breaks a
/// completed registry mutation.
/// </summary>
public sealed class AuditLogStore : IAuditLogStore
{
    private const long DefaultMaxBytes = 5L * 1024 * 1024;
    private readonly string _logPath;
    private readonly long _maxBytes;
    private readonly object _gate = new();

    public AuditLogStore(string? logPath = null, long maxBytes = DefaultMaxBytes)
    {
        _logPath = string.IsNullOrWhiteSpace(logPath) ? DefaultLogPath() : logPath;
        _maxBytes = maxBytes;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_logPath))!);
    }

    public static string DefaultLogPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RCMenuManager", "operations.log");

    public void Append(AuditRecord record)
    {
        lock (_gate)
        {
            try
            {
                RotateIfNeeded();
                var line = JsonSerializer.Serialize(record) + Environment.NewLine;
                File.AppendAllText(_logPath, line);
            }
            catch
            {
                // Audit I/O must never revert or throw over a succeeded write.
            }
        }
    }

    public IReadOnlyList<AuditRecord> ReadAll()
    {
        lock (_gate)
        {
            var results = new List<AuditRecord>();
            // Read oldest generation first so final order is chronological (reversed at end).
            foreach (var path in new[] { _logPath + ".2", _logPath + ".1", _logPath })
            {
                if (!File.Exists(path)) continue;
                try
                {
                    foreach (var line in File.ReadLines(path))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            var rec = JsonSerializer.Deserialize<AuditRecord>(line);
                            if (rec is not null) results.Add(rec);
                        }
                        catch
                        {
                            // Skip malformed line.
                        }
                    }
                }
                catch
                {
                    // Skip locked/unreadable file.
                }
            }
            results.Reverse();
            return results;
        }
    }

    private void RotateIfNeeded()
    {
        if (!File.Exists(_logPath)) return;
        var fi = new FileInfo(_logPath);
        if (fi.Length < _maxBytes) return;

        var gen1 = _logPath + ".1";
        var gen2 = _logPath + ".2";
        if (File.Exists(gen2)) File.Delete(gen2);
        if (File.Exists(gen1)) File.Move(gen1, gen2, overwrite: true);
        File.Move(_logPath, gen1, overwrite: true);
    }
}
