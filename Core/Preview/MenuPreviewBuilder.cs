using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Domain;

namespace RCMenuManager.Core.Preview;

public enum PreviewRowKind
{
    Item,
    Separator,
}

/// <summary>
/// One row in the right-click preview popup, linked by exact <see cref="EntryId"/>
/// (eliminating duplicate-display-name mismatch).
/// </summary>
public sealed class PreviewRow
{
    public PreviewRowKind Kind { get; init; } = PreviewRowKind.Item;
    public string Header { get; init; } = string.Empty;
    public string? Shortcut { get; init; }
    public string? EntryId { get; init; }
    public string? Badge { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool IsDefault { get; init; }
    public bool IsCheckable { get; init; }
    public bool IsChecked { get; init; }
    public bool IsNotice { get; init; }
    public ImageSource? ShellIcon { get; init; }
    public ImageSource? EntryIcon { get; init; }
    public IReadOnlyList<PreviewRow> Children { get; init; } = Array.Empty<PreviewRow>();

    public bool CanSelect => !string.IsNullOrEmpty(EntryId);
    public bool HasChildren => Children.Count > 0;

    public static PreviewRow Separator() => new() { Kind = PreviewRowKind.Separator };
}

public static class MenuPreviewBuilder
{
    public const string SimplifiedNoticeText = "系统菜单读取失败，以下为简化预览（可能缺少动态扩展项）";

    /// <summary>Builds preview rows directly from the reconciled live Windows Explorer menu.</summary>
    public static IReadOnlyList<PreviewRow> BuildFromLive(
        IReadOnlyList<ReconciledPreviewLink> liveLinks,
        IReadOnlyDictionary<string, MenuEntry> entriesById,
        IReadOnlyDictionary<string, ImageSource> iconsById)
    {
        return CollapseSeparators(liveLinks.Select(l => ConvertLink(l, entriesById, iconsById)).ToList());
    }

    /// <summary>Builds a clear fallback preview when live Explorer inspection is unavailable.</summary>
    public static IReadOnlyList<PreviewRow> BuildFallback(
        IReadOnlyList<MenuEntry> entries,
        bool showExtended,
        IReadOnlyDictionary<string, ImageSource>? iconsById = null)
    {
        var rows = new List<PreviewRow>
        {
            new()
            {
                Header = SimplifiedNoticeText,
                IsEnabled = false,
                IsNotice = true,
            },
            PreviewRow.Separator(),
        };

        var visible = entries
            .Where(e => e.Kind != MenuEntryKind.ExplorerBuiltIn)
            .Where(e => showExtended || !e.IsExtended)
            .ToList();

        foreach (var e in visible)
        {
            ImageSource? icon = null;
            iconsById?.TryGetValue(e.Id, out icon);
            rows.Add(new PreviewRow
            {
                Header = e.DisplayName,
                EntryId = e.Id,
                IsEnabled = !e.IsDisabled,
                Badge = e.IsDisabled ? "已禁用"
                    : e.IsExtended ? "Shift"
                    : e.Kind == MenuEntryKind.PackagedCommand ? "UWP"
                    : e.Kind == MenuEntryKind.ShellExtension ? "扩展"
                    : null,
                EntryIcon = icon,
                Children = e.Children.Select(c => new PreviewRow
                {
                    Header = c.DisplayName,
                    EntryId = c.Id,
                    IsEnabled = !c.IsDisabled,
                }).ToList(),
            });
        }

        return CollapseSeparators(rows);
    }

    private static PreviewRow ConvertLink(
        ReconciledPreviewLink link,
        IReadOnlyDictionary<string, MenuEntry> entriesById,
        IReadOnlyDictionary<string, ImageSource> iconsById)
    {
        if (link.Node.IsSeparator) return PreviewRow.Separator();

        var raw = link.Node.Text;
        string? shortcut = null;
        var tab = raw.IndexOf('\t');
        if (tab >= 0)
        {
            shortcut = raw[(tab + 1)..].Trim();
            raw = raw[..tab].TrimEnd();
        }

        MenuEntry? entry = null;
        ImageSource? entryIcon = null;
        if (!string.IsNullOrEmpty(link.EntryId))
        {
            entriesById.TryGetValue(link.EntryId, out entry);
            iconsById.TryGetValue(link.EntryId, out entryIcon);
        }

        string? badge = entry switch
        {
            { IsExtended: true } => "Shift",
            { Kind: MenuEntryKind.PackagedCommand } => "UWP",
            { Kind: MenuEntryKind.ShellExtension } => "扩展",
            _ => null,
        };

        return new PreviewRow
        {
            Header = raw,
            Shortcut = string.IsNullOrEmpty(shortcut) ? null : shortcut,
            EntryId = link.EntryId,
            Badge = badge,
            IsEnabled = link.Node.IsEnabled,
            IsDefault = link.Node.IsDefault,
            IsChecked = link.Node.IsChecked,
            ShellIcon = link.Node.Icon,
            EntryIcon = entryIcon,
            Children = CollapseSeparators(
                link.Children.Select(c => ConvertLink(c, entriesById, iconsById)).ToList()),
        };
    }

    private static IReadOnlyList<PreviewRow> CollapseSeparators(IReadOnlyList<PreviewRow> rows)
    {
        var result = new List<PreviewRow>(rows.Count);
        foreach (var r in rows)
        {
            if (r.Kind == PreviewRowKind.Separator &&
                (result.Count == 0 || result[^1].Kind == PreviewRowKind.Separator))
            {
                continue;
            }
            result.Add(r);
        }
        while (result.Count > 0 && result[^1].Kind == PreviewRowKind.Separator)
            result.RemoveAt(result.Count - 1);
        return result;
    }
}
