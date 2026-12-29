using System;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.Infrastructure.Storage;

namespace RCMenuManager.Core.Management;

/// <summary>
/// Single audited transaction funnel for ALL registry mutations:
/// elevation check → automatic pure-C# <c>.reg</c> backup → mutation →
/// <c>SHChangeNotify</c> → JSONL audit record.
/// </summary>
public sealed class WriteTransactionService
{
    private readonly IRegistryStore _store;
    private readonly IBackupManager _backup;
    private readonly IAuditLogStore _audit;
    private readonly Func<bool> _isAdmin;
    private readonly Action _notifyShell;

    public WriteTransactionService(
        IRegistryStore store,
        IBackupManager backup,
        IAuditLogStore audit,
        Func<bool> isAdmin,
        Action? notifyShell = null)
    {
        _store = store;
        _backup = backup;
        _audit = audit;
        _isAdmin = isAdmin;
        _notifyShell = notifyShell ?? ShellNotifier.NotifyAssociationsChanged;
    }

    public bool CanWrite(RegistryLocation location) =>
        location.WriteHive == Microsoft.Win32.RegistryHive.CurrentUser || _isAdmin();

    public string? Execute(
        RegistryLocation target,
        string scopeId,
        string keyName,
        string operation,
        Action<IRegistryStore, RegistryLocation> mutate,
        bool backupBefore = true)
    {
        var writable = target.ToWritable();
        if (!CanWrite(writable))
            throw new ElevationRequiredException(writable);

        string? backupPath = null;
        try
        {
            if (backupBefore)
                backupPath = _backup.Export(writable, scopeId, keyName);

            mutate(_store, writable);
            _notifyShell();
            _audit.Append(new AuditRecord(
                DateTime.UtcNow, scopeId, keyName, operation,
                writable.Hive, writable.SubKey, backupPath, Success: true, Error: null));
            return backupPath;
        }
        catch (Exception ex)
        {
            _audit.Append(new AuditRecord(
                DateTime.UtcNow, scopeId, keyName, operation,
                writable.Hive, writable.SubKey, backupPath, Success: false, Error: ex.Message));
            throw;
        }
    }

    public void RestoreBackup(BackupEntry backup, string scopeId, bool allowAclTakeover = false)
    {
        if (backup.Location is null)
            throw new InvalidOperationException("该备份文件缺少可识别的注册表路径，无法恢复。");

        var writable = backup.Location.Value.ToWritable();
        if (!CanWrite(writable))
            throw new ElevationRequiredException(writable);

        string? preSnapshot = null;
        try
        {
            preSnapshot = _backup.Export(writable, scopeId, $"{backup.KeyName}-pre-restore");
            _backup.Import(backup.FilePath, cleanTargetRoot: true, allowAclTakeover: allowAclTakeover);
            _notifyShell();
            _audit.Append(new AuditRecord(
                DateTime.UtcNow, scopeId, backup.KeyName, "Restore",
                writable.Hive, writable.SubKey, preSnapshot, Success: true, Error: null));
        }
        catch (Exception ex)
        {
            _audit.Append(new AuditRecord(
                DateTime.UtcNow, scopeId, backup.KeyName, "Restore",
                writable.Hive, writable.SubKey, preSnapshot, Success: false, Error: ex.Message));
            throw;
        }
    }
}
