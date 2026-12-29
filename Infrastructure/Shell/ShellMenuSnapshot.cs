using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace RCMenuManager.Infrastructure.Shell;

/// <summary>
/// Neutral representation of a single row returned directly by Windows Explorer's
/// <c>IContextMenu::QueryContextMenu</c>, enriched with <c>GCS_VERBW</c> and help text.
/// </summary>
public sealed class ShellMenuSnapshotNode
{
    public bool IsSeparator { get; init; }
    public string Text { get; init; } = string.Empty;
    public string? CanonicalVerb { get; init; }
    public string? HelpText { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool IsChecked { get; init; }
    public bool IsDefault { get; init; }
    public ImageSource? Icon { get; init; }
    public IReadOnlyList<ShellMenuSnapshotNode> Children { get; init; } = Array.Empty<ShellMenuSnapshotNode>();

    public override string ToString() => IsSeparator ? "---" : $"{Text} [{CanonicalVerb}]";
}
