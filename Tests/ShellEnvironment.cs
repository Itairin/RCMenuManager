using System;
using RCMenuManager.Domain;
using RCMenuManager.Infrastructure.Shell;

namespace RCMenuManager.Tests;

internal static class ShellEnvironment
{
    public static bool HasInteractiveDesktop { get; } = ProbeInteractiveDesktop();

    private static bool ProbeInteractiveDesktop()
    {
        try
        {
            var nodes = ShellMenuInspector.Instance.TryReadMenu(ScopeDefinition.Desktop, extendedVerbs: false);
            return nodes is { Count: > 0 };
        }
        catch
        {
            return false;
        }
    }
}
