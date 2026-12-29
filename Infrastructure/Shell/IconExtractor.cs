using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RCMenuManager.Infrastructure.Shell;

/// <summary>
/// DPI-friendly icon extraction and async resource enumeration backed by Shell32
/// (<c>SHDefExtractIconW</c> / <c>ExtractIconExW</c>) with frozen BitmapSource caching.
/// </summary>
public sealed class IconExtractor
{
    private readonly ConcurrentDictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ImageSource? Resolve(string? expression, int size = 32)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;
        var cacheKey = $"{expression}|{size}";
        if (_cache.TryGetValue(cacheKey, out var cached)) return cached;

        var image = LoadFromExpression(expression, size);
        _cache[cacheKey] = image;
        return image;
    }

    public ImageSource? ResolveForFile(string? filePath, int size = 32)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        var cacheKey = $"file:{filePath}|{size}";
        if (_cache.TryGetValue(cacheKey, out var cached)) return cached;

        var image = LoadAssociatedFileIcon(filePath);
        _cache[cacheKey] = image;
        return image;
    }

    public Task<IReadOnlyList<(string Expression, ImageSource Image)>> EnumerateIconsAsync(
        string filePath,
        int maxCount = 96,
        CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<(string, ImageSource)>>(() =>
        {
            var results = new List<(string, ImageSource)>();
            if (string.IsNullOrWhiteSpace(filePath)) return results;

            var expanded = Environment.ExpandEnvironmentVariables(filePath.Trim('"'));
            if (!File.Exists(expanded))
            {
                var sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), expanded);
                if (File.Exists(sys)) expanded = sys;
                else return results;
            }

            var total = (int)ExtractIconExW(expanded, -1, null, null, 0);
            var limit = Math.Min(Math.Max(total, 0), maxCount);
            for (var i = 0; i < limit; i++)
            {
                ct.ThrowIfCancellationRequested();
                var img = LoadByIndex(expanded, i, 32);
                if (img is not null)
                    results.Add(($"{filePath},{i}", img));
            }
            return results;
        }, ct);

    public static (string Path, int Index) ParseIconExpression(string expression)
    {
        var raw = expression.Trim();
        if (raw.StartsWith('"'))
        {
            var endQuote = raw.IndexOf('"', 1);
            if (endQuote > 1)
            {
                var quotedPath = raw[1..endQuote];
                var rest = raw[(endQuote + 1)..].TrimStart(',', ' ');
                return int.TryParse(rest, out var qi) ? (quotedPath, qi) : (quotedPath, 0);
            }
        }

        var comma = raw.LastIndexOf(',');
        if (comma > 0 && int.TryParse(raw[(comma + 1)..].Trim(), out var idx))
            return (raw[..comma].Trim(), idx);

        return (raw, 0);
    }

    private static ImageSource? LoadFromExpression(string expression, int size)
    {
        try
        {
            var (rawPath, index) = ParseIconExpression(expression);
            if (string.IsNullOrWhiteSpace(rawPath)) return null;

            var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim('"'));
            if (!File.Exists(expanded))
            {
                var inSys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), expanded);
                if (File.Exists(inSys)) expanded = inSys;
                else return null;
            }

            if (expanded.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) && index == 0)
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(expanded, UriKind.Absolute);
                bmp.DecodePixelWidth = size;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }

            return LoadByIndex(expanded, index, size);
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? LoadByIndex(string filePath, int index, int size)
    {
        IntPtr hIcon = IntPtr.Zero;
        try
        {
            var hr = SHDefExtractIconW(filePath, index, 0, out hIcon, out _, (uint)size);
            if (hr != 0 || hIcon == IntPtr.Zero)
            {
                var large = new IntPtr[1];
                var extracted = ExtractIconExW(filePath, index, large, null, 1);
                if (extracted > 0 && large[0] != IntPtr.Zero)
                    hIcon = large[0];
            }
            if (hIcon == IntPtr.Zero) return null;

            var src = Imaging.CreateBitmapSourceFromHIcon(
                hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(size, size));
            src.Freeze();
            return src;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
        }
    }

    private static ImageSource? LoadAssociatedFileIcon(string filePath)
    {
        try
        {
            var info = new SHFILEINFO();
            var res = SHGetFileInfoW(filePath, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_SMALLICON);
            if (res == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                DestroyIcon(info.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    private const uint SHGFI_ICON = 0x100;
    private const uint SHGFI_SMALLICON = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIconW(
        string pszIconFile, int iIndex, uint uFlags,
        out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIconSize);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(
        string szFileName, int nIconIndex,
        IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(
        string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
