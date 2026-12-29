using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;

namespace RCMenuManager.Core.Management;

/// <summary>
/// Unified CRUD + enable/disable + raw-value editor service for EVERY menu entry
/// type: ClassicVerb, ShellExtension, PackagedCommand (MSIX), ShellNew, and SendTo.
/// </summary>
public sealed class MenuMutationService
{
    private readonly WriteTransactionService _tx;
    private readonly IRegistryStore _store;

    public MenuMutationService(WriteTransactionService tx, IRegistryStore store)
    {
        _tx = tx;
        _store = store;
    }

    // =====================================================
    // Classic Verbs
    // =====================================================

    public void CreateRootVerb(RegistryLocation scopeShellLoc, string scopeId, VerbDraft draft, bool allowAclTakeover = false)
    {
        if (string.IsNullOrWhiteSpace(draft.VerbName))
            throw new ArgumentException("Verb 名称不能为空。", nameof(draft));

        var verbLoc = scopeShellLoc.ToWritable().Child(draft.VerbName.Trim());
        if (_store.KeyExists(verbLoc.Hive, verbLoc.SubKey))
            throw new RegistryConflictException(verbLoc);

        _tx.Execute(
            verbLoc, scopeId, draft.VerbName.Trim(),
            draft.IsParentOnly ? "CreateParent" : "CreateRoot",
            (s, loc) => ApplyNewVerbDraft(s, loc, draft, allowAclTakeover),
            backupBefore: false);
    }

    public void CreateChildVerb(RegistryLocation parentVerbLoc, string scopeId, VerbDraft draft, bool allowAclTakeover = false)
    {
        if (string.IsNullOrWhiteSpace(draft.VerbName))
            throw new ArgumentException("Verb 名称不能为空。", nameof(draft));

        var parentWritable = parentVerbLoc.ToWritable();
        var parentShell = parentWritable.Child("shell");
        var childLoc = parentShell.Child(draft.VerbName.Trim());
        if (_store.KeyExists(childLoc.Hive, childLoc.SubKey))
            throw new RegistryConflictException(childLoc);

        _tx.Execute(
            childLoc, scopeId, draft.VerbName.Trim(),
            "CreateChild",
            (s, loc) =>
            {
                if (!s.KeyExists(parentShell.Hive, parentShell.SubKey))
                    s.CreateSubKey(parentShell.Hive, parentShell.SubKey, allowAclTakeover);
                ApplyNewVerbDraft(s, loc, draft, allowAclTakeover);
            },
            backupBefore: false);
    }

    public void SaveVerbEdits(
        RegistryLocation verbLoc,
        string scopeId,
        string verbName,
        VerbDraft draft,
        bool includeCommand,
        bool allowAclTakeover = false)
    {
        _tx.Execute(verbLoc, scopeId, verbName, "SaveVerb", (s, loc) =>
        {
            var nameChanged = !draft.HasInferredName
                || !string.Equals(draft.DisplayName, draft.OriginalDisplayName, StringComparison.Ordinal);

            if (nameChanged)
            {
                s.SetStringValue(loc.Hive, loc.SubKey, string.Empty, draft.DisplayName, allowAclTakeover);
                if (draft.HasMuiVerb && !string.IsNullOrEmpty(draft.DisplayName))
                    s.SetStringValue(loc.Hive, loc.SubKey, "MUIVerb", draft.DisplayName, allowAclTakeover);
            }

            if (includeCommand)
            {
                var cmdLoc = loc.Child("command");
                var kind = draft.UseExpandStringCommand || draft.Command.Contains('%')
                    ? RegistryValueKind.ExpandString
                    : RegistryValueKind.String;
                s.SetValue(cmdLoc.Hive, cmdLoc.SubKey, string.Empty, draft.Command, kind, allowAclTakeover);
            }

            if (string.IsNullOrEmpty(draft.IconExpression))
                s.DeleteValue(loc.Hive, loc.SubKey, "Icon", allowAclTakeover);
            else
                s.SetStringValue(loc.Hive, loc.SubKey, "Icon", draft.IconExpression, allowAclTakeover);

            SetFlag(s, loc, "Extended", draft.IsExtended, allowAclTakeover);
            SetFlag(s, loc, "HasLUAShield", draft.HasLuaShield, allowAclTakeover);
            SetFlag(s, loc, "SeparatorBefore", draft.SeparatorBefore, allowAclTakeover);
            SetFlag(s, loc, "SeparatorAfter", draft.SeparatorAfter, allowAclTakeover);

            if (string.IsNullOrWhiteSpace(draft.AppliesTo))
                s.DeleteValue(loc.Hive, loc.SubKey, "AppliesTo", allowAclTakeover);
            else
                s.SetStringValue(loc.Hive, loc.SubKey, "AppliesTo", draft.AppliesTo.Trim(), allowAclTakeover);

            if (IsTopOrBottom(draft.Position))
                s.SetStringValue(loc.Hive, loc.SubKey, "Position", draft.Position, allowAclTakeover);
            else
                s.DeleteValue(loc.Hive, loc.SubKey, "Position", allowAclTakeover);
        });
    }

    /// <summary>
    /// Disables a classic verb thoroughly by writing BOTH <c>LegacyDisable</c> AND
    /// <c>ProgrammaticAccessOnly</c>, defeating Explorer versions that ignore one flag.
    /// </summary>
    public void DisableClassicVerb(RegistryLocation verbLoc, string scopeId, string verbName, bool allowAclTakeover = false)
    {
        _tx.Execute(verbLoc, scopeId, verbName, "DisableVerb", (s, loc) =>
        {
            s.SetStringValue(loc.Hive, loc.SubKey, "ProgrammaticAccessOnly", string.Empty, allowAclTakeover);
            s.SetStringValue(loc.Hive, loc.SubKey, "LegacyDisable", string.Empty, allowAclTakeover);
        });
    }

    /// <summary>
    /// Re-enables a classic verb thoroughly: clears <c>ProgrammaticAccessOnly</c>,
    /// clears <c>LegacyDisable</c>, and converts <c>HideBasedOnVelocityId</c> into
    /// <c>ShowBasedOnVelocityId</c> (fixing stubborn Win10/11 hidden items like <c>cmd</c>).
    /// </summary>
    public void EnableClassicVerb(RegistryLocation verbLoc, string scopeId, string verbName, bool allowAclTakeover = false)
    {
        _tx.Execute(verbLoc, scopeId, verbName, "EnableVerb", (s, loc) =>
        {
            s.DeleteValue(loc.Hive, loc.SubKey, "ProgrammaticAccessOnly", allowAclTakeover);
            s.DeleteValue(loc.Hive, loc.SubKey, "LegacyDisable", allowAclTakeover);

            if (s.ValueExists(loc.Hive, loc.SubKey, "HideBasedOnVelocityId"))
            {
                var velId = s.GetValue(loc.Hive, loc.SubKey, "HideBasedOnVelocityId");
                s.DeleteValue(loc.Hive, loc.SubKey, "HideBasedOnVelocityId", allowAclTakeover);
                if (velId is not null)
                    s.SetValue(loc.Hive, loc.SubKey, "ShowBasedOnVelocityId", velId, RegistryValueKind.DWord, allowAclTakeover);
            }
        });
    }

    public void DeleteClassicVerb(
        RegistryLocation verbLoc,
        string scopeId,
        string verbName,
        bool removeFromSubCommandsOnly = false,
        RegistryLocation? subCommandsOwner = null,
        bool allowAclTakeover = false)
    {
        if (removeFromSubCommandsOnly && subCommandsOwner is { } owner)
        {
            _tx.Execute(owner, scopeId, verbName, "RemoveSubCommand", (s, loc) =>
            {
                var raw = s.GetValue(loc.Hive, loc.SubKey, "SubCommands");
                if (raw is string[] arr)
                {
                    var filtered = arr.Where(v => !string.Equals(v.Trim(), verbName, StringComparison.OrdinalIgnoreCase)).ToArray();
                    s.SetValue(loc.Hive, loc.SubKey, "SubCommands", filtered, RegistryValueKind.MultiString, allowAclTakeover);
                }
                else if (raw is string str)
                {
                    var parts = str.Split(';', StringSplitOptions.RemoveEmptyEntries)
                        .Select(p => p.Trim())
                        .Where(p => !string.Equals(p, verbName, StringComparison.OrdinalIgnoreCase));
                    s.SetStringValue(loc.Hive, loc.SubKey, "SubCommands", string.Join(";", parts), allowAclTakeover);
                }
            });
            return;
        }

        _tx.Execute(verbLoc, scopeId, verbName, "DeleteVerb", (s, loc) =>
            s.DeleteSubKeyTree(loc.Hive, loc.SubKey, allowAclTakeover));
    }

    // =====================================================
    // Raw Registry Value Editor (Full Actual Content Control)
    // =====================================================

    public void SetRawValue(
        RegistryLocation keyLoc,
        string scopeId,
        string keyName,
        string valueName,
        RegistryValueKind kind,
        object value,
        bool allowAclTakeover = false)
    {
        _tx.Execute(keyLoc, scopeId, keyName, "SetRawValue", (s, loc) =>
            s.SetValue(loc.Hive, loc.SubKey, valueName, value, kind, allowAclTakeover));
    }

    public void DeleteRawValue(
        RegistryLocation keyLoc,
        string scopeId,
        string keyName,
        string valueName,
        bool allowAclTakeover = false)
    {
        _tx.Execute(keyLoc, scopeId, keyName, "DeleteRawValue", (s, loc) =>
            s.DeleteValue(loc.Hive, loc.SubKey, valueName, allowAclTakeover));
    }

    // =====================================================
    // COM Shell Extensions & Win11 MSIX Packaged Commands
    // =====================================================

    /// <summary>
    /// Blocks or unblocks any CLSID (COM shellex or Win11 MSIX <c>IExplorerCommand</c>)
    /// using the real Windows <c>Shell Extensions\Blocked</c> key. Defaults to HKCU
    /// (zero UAC required!).
    /// </summary>
    public void SetClsidBlocked(
        string clsid,
        bool blocked,
        RegistryHive hive = RegistryHive.CurrentUser,
        string scopeId = "ShellExt",
        string? friendlyName = null,
        bool allowAclTakeover = false)
    {
        var norm = MenuEntry.NormalizeClsid(clsid)
            ?? throw new ArgumentException($"无效的 CLSID：{clsid}", nameof(clsid));

        var subKey = hive == RegistryHive.LocalMachine
            ? ShellExtensionScanner.BlockedSubKeyHklm
            : ShellExtensionScanner.BlockedSubKeyHkcu;
        var loc = new RegistryLocation(hive, subKey);

        _tx.Execute(loc, scopeId, norm, blocked ? "BlockClsid" : "UnblockClsid", (s, target) =>
        {
            if (blocked)
                s.SetStringValue(target.Hive, target.SubKey, norm, friendlyName ?? string.Empty, allowAclTakeover);
            else
                s.DeleteValue(target.Hive, target.SubKey, norm, allowAclTakeover);
        });
    }

    /// <summary>
    /// Disables or re-enables a COM <c>shellex</c> handler for THIS scope only by
    /// moving its key between <c>ContextMenuHandlers\&lt;name&gt;</c> and
    /// <c>-ContextMenuHandlers\&lt;name&gt;</c> (exact whitespace preserved).
    /// </summary>
    public void ToggleShellExtensionPerScope(RegistryLocation handlerLoc, string scopeId, string keyName, bool allowAclTakeover = false)
    {
        var writable = handlerLoc.ToWritable();
        var parent = writable.Parent
            ?? throw new InvalidOperationException($"无法定位父键：{writable.FullPath}");
        var parentLeaf = parent.LeafName;
        var grandParent = parent.Parent
            ?? throw new InvalidOperationException($"无法定位祖父键：{writable.FullPath}");

        var isCurrentlyDisabled = parentLeaf.StartsWith('-');
        var newParentLeaf = isCurrentlyDisabled
            ? parentLeaf.TrimStart('-')
            : "-" + parentLeaf;
        var destLoc = grandParent.Child(newParentLeaf).Child(writable.LeafName);

        _tx.Execute(writable, scopeId, keyName, isCurrentlyDisabled ? "EnableShellExtScope" : "DisableShellExtScope",
            (s, src) =>
            {
                s.MoveSubKeyTree(src.Hive, src.SubKey, destLoc.Hive, destLoc.SubKey, allowAclTakeover);
                // Also strip any leading '-' prefix inside the default CLSID value if re-enabling.
                if (isCurrentlyDisabled)
                {
                    var def = s.GetStringValue(destLoc.Hive, destLoc.SubKey, string.Empty);
                    if (!string.IsNullOrEmpty(def) && def.TrimStart().StartsWith('-'))
                        s.SetStringValue(destLoc.Hive, destLoc.SubKey, string.Empty, def.TrimStart().TrimStart('-'), allowAclTakeover);
                }
            });
    }

    public void DeleteShellExtension(RegistryLocation handlerLoc, string scopeId, string keyName, bool allowAclTakeover = false)
    {
        _tx.Execute(handlerLoc, scopeId, keyName, "DeleteShellExt", (s, loc) =>
            s.DeleteSubKeyTree(loc.Hive, loc.SubKey, allowAclTakeover));
    }

    // =====================================================
    // ShellNew ("新建")
    // =====================================================

    public void CreateShellNew(ShellNewDraft draft, bool allowAclTakeover = false)
    {
        if (string.IsNullOrWhiteSpace(draft.Extension))
            throw new ArgumentException("扩展名不能为空。", nameof(draft));
        var ext = draft.Extension.Trim();
        if (!ext.StartsWith('.')) ext = "." + ext;
        ext = ext.ToLowerInvariant();

        var loc = new RegistryLocation(RegistryHive.CurrentUser, $@"Software\Classes\{ext}\ShellNew");
        _tx.Execute(loc, "ShellNew", ext, "CreateShellNew", (s, target) =>
            ApplyShellNewDraft(s, target, draft, allowAclTakeover), backupBefore: false);
    }

    public void SaveShellNew(RegistryLocation shellNewLoc, ShellNewDraft draft, bool allowAclTakeover = false)
    {
        _tx.Execute(shellNewLoc, "ShellNew", draft.Extension, "SaveShellNew", (s, target) =>
            ApplyShellNewDraft(s, target, draft, allowAclTakeover));
    }

    public void ToggleShellNew(RegistryLocation shellNewLoc, string ext, bool allowAclTakeover = false)
    {
        var writable = shellNewLoc.ToWritable();
        var parent = writable.Parent
            ?? throw new InvalidOperationException($"无法定位父键：{writable.FullPath}");
        var isDisabled = writable.LeafName.StartsWith('-');
        var newLeaf = isDisabled ? writable.LeafName.TrimStart('-') : "-" + writable.LeafName;
        var dest = parent.Child(newLeaf);

        _tx.Execute(writable, "ShellNew", ext, isDisabled ? "EnableShellNew" : "DisableShellNew",
            (s, src) => s.MoveSubKeyTree(src.Hive, src.SubKey, dest.Hive, dest.SubKey, allowAclTakeover));
    }

    public void DeleteShellNew(RegistryLocation shellNewLoc, string ext, bool allowAclTakeover = false)
    {
        _tx.Execute(shellNewLoc, "ShellNew", ext, "DeleteShellNew",
            (s, loc) => s.DeleteSubKeyTree(loc.Hive, loc.SubKey, allowAclTakeover));
    }

    private static void ApplyShellNewDraft(IRegistryStore s, RegistryLocation loc, ShellNewDraft draft, bool allowAclTakeover)
    {
        s.CreateSubKey(loc.Hive, loc.SubKey, allowAclTakeover);
        s.DeleteValue(loc.Hive, loc.SubKey, "NullFile", allowAclTakeover);
        s.DeleteValue(loc.Hive, loc.SubKey, "FileName", allowAclTakeover);
        s.DeleteValue(loc.Hive, loc.SubKey, "Command", allowAclTakeover);

        switch (draft.Mode)
        {
            case "FileName":
                s.SetStringValue(loc.Hive, loc.SubKey, "FileName", draft.Value ?? string.Empty, allowAclTakeover);
                break;
            case "Command":
                s.SetStringValue(loc.Hive, loc.SubKey, "Command", draft.Value ?? string.Empty, allowAclTakeover);
                break;
            default:
                s.SetStringValue(loc.Hive, loc.SubKey, "NullFile", string.Empty, allowAclTakeover);
                break;
        }

        if (!string.IsNullOrWhiteSpace(draft.DisplayName))
            s.SetStringValue(loc.Hive, loc.SubKey, "ItemName", draft.DisplayName.Trim(), allowAclTakeover);
        if (!string.IsNullOrWhiteSpace(draft.IconPath))
            s.SetStringValue(loc.Hive, loc.SubKey, "IconPath", draft.IconPath.Trim(), allowAclTakeover);
        else
            s.DeleteValue(loc.Hive, loc.SubKey, "IconPath", allowAclTakeover);
    }

    // =====================================================
    // SendTo ("发送到")
    // =====================================================

    public string CreateSendTo(SendToDraft draft, string? sendToDir = null)
    {
        if (string.IsNullOrWhiteSpace(draft.DisplayName))
            throw new ArgumentException("显示名称不能为空。", nameof(draft));
        if (string.IsNullOrWhiteSpace(draft.TargetPath))
            throw new ArgumentException("目标程序/路径不能为空。", nameof(draft));

        var dir = string.IsNullOrWhiteSpace(sendToDir) ? SendToScanner.DefaultSendToDir() : sendToDir;
        Directory.CreateDirectory(dir);
        var safeName = SanitizeFileName(draft.DisplayName.Trim());
        var lnkPath = Path.Combine(dir, safeName + ".lnk");
        ShellShortcutHelper.Write(lnkPath, draft.TargetPath.Trim(), draft.Arguments, draft.IconPath);
        ShellNotifier.NotifyAssociationsChanged();
        return lnkPath;
    }

    public string SaveSendTo(string existingPath, SendToDraft draft)
    {
        if (!File.Exists(existingPath))
            throw new FileNotFoundException("SendTo 文件不存在。", existingPath);

        var dir = Path.GetDirectoryName(existingPath)!;
        var isHidden = (File.GetAttributes(existingPath) & FileAttributes.Hidden) != 0;
        var targetPath = existingPath;

        if (existingPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var desiredName = SanitizeFileName(draft.DisplayName.Trim()) + ".lnk";
            var desiredPath = Path.Combine(dir, desiredName);
            if (!string.Equals(existingPath, desiredPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(existingPath, desiredPath, overwrite: true);
                targetPath = desiredPath;
            }
            ShellShortcutHelper.Write(targetPath, draft.TargetPath.Trim(), draft.Arguments, draft.IconPath);
        }
        else
        {
            var ext = Path.GetExtension(existingPath);
            var desiredPath = Path.Combine(dir, SanitizeFileName(draft.DisplayName.Trim()) + ext);
            if (!string.Equals(existingPath, desiredPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(existingPath, desiredPath, overwrite: true);
                targetPath = desiredPath;
            }
        }

        if (isHidden) File.SetAttributes(targetPath, File.GetAttributes(targetPath) | FileAttributes.Hidden);
        ShellNotifier.NotifyAssociationsChanged();
        return targetPath;
    }

    public void ToggleSendTo(string filePath)
    {
        if (!File.Exists(filePath)) return;
        var attrs = File.GetAttributes(filePath);
        if ((attrs & FileAttributes.Hidden) != 0)
            File.SetAttributes(filePath, attrs & ~FileAttributes.Hidden);
        else
            File.SetAttributes(filePath, attrs | FileAttributes.Hidden);
        ShellNotifier.NotifyAssociationsChanged();
    }

    public void DeleteSendTo(string filePath)
    {
        if (File.Exists(filePath)) File.Delete(filePath);
        ShellNotifier.NotifyAssociationsChanged();
    }

    // =====================================================
    // Helpers
    // =====================================================

    private static void ApplyNewVerbDraft(IRegistryStore s, RegistryLocation loc, VerbDraft draft, bool allowAclTakeover)
    {
        s.CreateSubKey(loc.Hive, loc.SubKey, allowAclTakeover);
        if (!string.IsNullOrEmpty(draft.DisplayName))
            s.SetStringValue(loc.Hive, loc.SubKey, string.Empty, draft.DisplayName, allowAclTakeover);
        if (!string.IsNullOrEmpty(draft.IconExpression))
            s.SetStringValue(loc.Hive, loc.SubKey, "Icon", draft.IconExpression, allowAclTakeover);
        SetFlag(s, loc, "Extended", draft.IsExtended, allowAclTakeover);
        SetFlag(s, loc, "HasLUAShield", draft.HasLuaShield, allowAclTakeover);
        SetFlag(s, loc, "SeparatorBefore", draft.SeparatorBefore, allowAclTakeover);
        SetFlag(s, loc, "SeparatorAfter", draft.SeparatorAfter, allowAclTakeover);
        if (!string.IsNullOrWhiteSpace(draft.AppliesTo))
            s.SetStringValue(loc.Hive, loc.SubKey, "AppliesTo", draft.AppliesTo.Trim(), allowAclTakeover);
        if (IsTopOrBottom(draft.Position))
            s.SetStringValue(loc.Hive, loc.SubKey, "Position", draft.Position, allowAclTakeover);

        if (draft.IsParentOnly)
        {
            var nested = loc.Child("shell");
            s.CreateSubKey(nested.Hive, nested.SubKey, allowAclTakeover);
        }
        else if (!string.IsNullOrEmpty(draft.Command))
        {
            var cmdLoc = loc.Child("command");
            var kind = draft.UseExpandStringCommand || draft.Command.Contains('%')
                ? RegistryValueKind.ExpandString
                : RegistryValueKind.String;
            s.SetValue(cmdLoc.Hive, cmdLoc.SubKey, string.Empty, draft.Command, kind, allowAclTakeover);
        }
    }

    private static void SetFlag(IRegistryStore s, RegistryLocation loc, string name, bool enabled, bool allowAclTakeover)
    {
        if (enabled) s.SetStringValue(loc.Hive, loc.SubKey, name, string.Empty, allowAclTakeover);
        else s.DeleteValue(loc.Hive, loc.SubKey, name, allowAclTakeover);
    }

    private static bool IsTopOrBottom(string? pos) =>
        string.Equals(pos, "Top", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(pos, "Bottom", StringComparison.OrdinalIgnoreCase);

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray());
    }
}
