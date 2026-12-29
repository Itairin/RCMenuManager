using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace RCMenuManager.Infrastructure.Shell;

/// <summary>
/// Resolves Windows indirect MUI resource strings (e.g. <c>@shell32.dll,-8506</c>)
/// via <c>SHLoadIndirectString</c> with a thread-safe process cache.
/// </summary>
public static class MuiResourceResolver
{
    private static readonly ConcurrentDictionary<string, string?> Cache = new(StringComparer.Ordinal);

    public static bool IsIndirectReference(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && raw.TrimStart().StartsWith('@');

    public static string? Resolve(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!IsIndirectReference(raw)) return raw;

        return Cache.GetOrAdd(raw, static expr =>
        {
            var sb = new StringBuilder(512);
            var hr = SHLoadIndirectString(expr, sb, sb.Capacity, IntPtr.Zero);
            if (hr != 0) return null;
            var resolved = sb.ToString().Trim();
            return resolved.Length == 0 ? null : resolved;
        });
    }

    public static void ClearCache() => Cache.Clear();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(
        string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);
}
