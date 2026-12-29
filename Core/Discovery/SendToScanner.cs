using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Shell;

namespace RCMenuManager.Core.Discovery;

/// <summary>
/// Scans the user's "发送到" (<c>%APPDATA%\Microsoft\Windows\SendTo</c>) folder.
/// Hidden files represent disabled entries and can be toggled cleanly without deletion.
/// </summary>
public sealed class SendToScanner
{
    private readonly string _sendToDir;

    public SendToScanner(string? sendToDir = null)
    {
        _sendToDir = string.IsNullOrWhiteSpace(sendToDir) ? DefaultSendToDir() : sendToDir;
    }

    public static string DefaultSendToDir() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "Windows", "SendTo");

    public string SendToDirectory => _sendToDir;

    public IReadOnlyList<MenuEntry> Scan()
    {
        if (!Directory.Exists(_sendToDir)) return Array.Empty<MenuEntry>();

        var results = new List<MenuEntry>();
        foreach (var file in Directory.EnumerateFiles(_sendToDir))
        {
            var fileName = Path.GetFileName(file);
            if (string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var attrs = File.GetAttributes(file);
                var isHidden = (attrs & FileAttributes.Hidden) != 0;
                var displayName = Path.GetFileNameWithoutExtension(file);
                string? target = null;
                string? args = null;
                string? icon = null;

                if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var info = ShellShortcutHelper.Read(file);
                    if (info is not null)
                    {
                        target = info.TargetPath;
                        args = info.Arguments;
                        if (!string.IsNullOrWhiteSpace(info.IconLocation))
                            icon = $"{info.IconLocation},{info.IconIndex}";
                        else if (!string.IsNullOrWhiteSpace(target))
                            icon = $"{target},0";
                    }
                }

                results.Add(new MenuEntry
                {
                    Id = $"sendto:{fileName.ToLowerInvariant()}",
                    Kind = MenuEntryKind.SendTo,
                    DisplayName = displayName,
                    CleanDisplayName = displayName,
                    KeyName = fileName,
                    FilePath = file,
                    ShortcutTarget = target,
                    ShortcutArguments = args,
                    Command = string.IsNullOrEmpty(args) ? (target ?? string.Empty) : $"{target} {args}",
                    IconExpression = icon,
                    SourceClassLabel = "SendTo",
                    IsDisabled = isHidden,
                    DisableReason = isHidden ? DisableMechanism.HiddenFileAttribute : DisableMechanism.None,
                });
            }
            catch
            {
                // Skip unreadable entries.
            }
        }

        return results.OrderBy(r => r.IsDisabled).ThenBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
