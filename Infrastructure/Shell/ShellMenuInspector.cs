using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RCMenuManager.Domain;

namespace RCMenuManager.Infrastructure.Shell;

/// <summary>
/// Queries Windows Explorer's live <c>IContextMenu</c> for a scope or dropped object,
/// extracting labels, canonical verbs (<c>GCS_VERBW</c> on top-level leaf items),
/// submenus, state, and bitmaps.
/// </summary>
public interface IShellMenuInspector
{
    IReadOnlyList<ShellMenuSnapshotNode>? TryReadMenu(
        ScopeDefinition scope,
        bool extendedVerbs,
        string? targetPath = null);

    void Invalidate();
}

public sealed class ShellMenuInspector : IShellMenuInspector
{
    public static ShellMenuInspector Instance { get; } = new();

    private static readonly TimeSpan FailureCooldown = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private readonly Dictionary<string, IReadOnlyList<ShellMenuSnapshotNode>> _menuCache = new();
    private readonly Dictionary<string, DateTime> _menuFailedAt = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _readGates = new();
    private int _generation;

    public IReadOnlyList<ShellMenuSnapshotNode>? TryReadMenu(
        ScopeDefinition scope,
        bool extendedVerbs,
        string? targetPath = null)
    {
        if (!scope.IsShellContextScope) return null;

        var key = scope.ScopeId
            + (extendedVerbs ? "|ext" : "|norm")
            + (string.IsNullOrEmpty(targetPath) ? string.Empty : "|" + targetPath);

        if (TryGetCached(key, out var cached)) return cached;

        var gate = _readGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        gate.Wait();
        try
        {
            if (TryGetCached(key, out cached)) return cached;

            var gen = Volatile.Read(ref _generation);
            IReadOnlyList<ShellMenuSnapshotNode>? nodes;
            try
            {
                nodes = ReadMenuInternal(scope, extendedVerbs, targetPath);
            }
            catch
            {
                nodes = null;
            }

            lock (_gate)
            {
                if (gen != _generation) return nodes;
                if (nodes is { Count: > 0 })
                {
                    _menuCache[key] = nodes;
                    _menuFailedAt.Remove(key);
                }
                else
                {
                    _menuFailedAt[key] = DateTime.UtcNow;
                }
            }
            return nodes;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _menuCache.Clear();
            _menuFailedAt.Clear();
            _generation++;
        }
    }

    private bool TryGetCached(string key, out IReadOnlyList<ShellMenuSnapshotNode>? nodes)
    {
        lock (_gate)
        {
            if (_menuCache.TryGetValue(key, out var hit))
            {
                nodes = hit;
                return true;
            }
            if (_menuFailedAt.TryGetValue(key, out var at) && DateTime.UtcNow - at < FailureCooldown)
            {
                nodes = null;
                return true;
            }
            nodes = null;
            return false;
        }
    }

    private static IReadOnlyList<ShellMenuSnapshotNode>? ReadMenuInternal(
        ScopeDefinition scope,
        bool extendedVerbs,
        string? targetPath)
    {
        if (!string.IsNullOrEmpty(targetPath))
        {
            if (Directory.Exists(targetPath))
            {
                return scope.Kind == ScopeKind.FolderBackground
                    ? RunSta(() => ShellMenuCom.ReadBackground(targetPath, extendedVerbs), TimeSpan.FromSeconds(10))
                    : RunSta(() => ShellMenuCom.ReadItem(targetPath, extendedVerbs), TimeSpan.FromSeconds(10));
            }
            if (File.Exists(targetPath))
            {
                return RunSta(() => ShellMenuCom.ReadItem(targetPath, extendedVerbs), TimeSpan.FromSeconds(10));
            }
        }

        return scope.Kind switch
        {
            ScopeKind.Desktop => RunSta(() => ShellMenuCom.ReadBackground(null, extendedVerbs), TimeSpan.FromSeconds(10)),
            ScopeKind.FolderBackground => RunSta(() => ShellMenuCom.ReadBackground(PreviewPlaceholder.Folder(), extendedVerbs), TimeSpan.FromSeconds(10)),
            ScopeKind.Folder => RunSta(() => ShellMenuCom.ReadItem(PreviewPlaceholder.Folder(), extendedVerbs), TimeSpan.FromSeconds(10)),
            ScopeKind.Drive => RunSta(() => ShellMenuCom.ReadItem((Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\", extendedVerbs), TimeSpan.FromSeconds(10)),
            ScopeKind.FileExtension when !string.IsNullOrEmpty(scope.Extension) =>
                RunSta(() => ShellMenuCom.ReadItem(PreviewPlaceholder.File("sample" + scope.Extension), extendedVerbs), TimeSpan.FromSeconds(10)),
            ScopeKind.AllFiles or ScopeKind.AllFilesystemObjects =>
                RunSta(() => ShellMenuCom.ReadItem(PreviewPlaceholder.File("sample.dat"), extendedVerbs), TimeSpan.FromSeconds(10)),
            _ => null,
        };
    }

    private static T? RunSta<T>(Func<T?> work, TimeSpan timeout) where T : class
    {
        T? result = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(timeout))
            return null;
        return failure is null ? result : null;
    }
}

internal static class PreviewPlaceholder
{
    public static string File(string fileName)
    {
        var dir = RootDir();
        var path = Path.Combine(dir, fileName);
        if (!System.IO.File.Exists(path))
            System.IO.File.WriteAllBytes(path, Array.Empty<byte>());
        return path;
    }

    public static string Folder()
    {
        var path = Path.Combine(RootDir(), "sample-folder");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string RootDir()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RCMenuManager", "preview");
        Directory.CreateDirectory(dir);
        return dir;
    }
}

internal static class ShellMenuCom
{
    private const uint IdCmdFirst = 1;
    private const uint IdCmdLast = 0x7FFF;

    private const uint MF_BYPOSITION = 0x0400;
    private const uint MF_CHECKED = 0x0008;
    private const uint MF_GRAYED = 0x0001;
    private const uint MF_DEFAULT = 0x1000;

    private const uint CMF_CANRENAME = 0x00000010;
    private const uint CMF_EXTENDEDVERBS = 0x00000020;

    private const uint GCS_VERBW = 0x00000004;

    private const int MIIM_STATE = 0x00000001;
    private const int MIIM_ID = 0x00000002;
    private const int MIIM_SUBMENU = 0x00000004;
    private const int MIIM_BITMAP = 0x00000080;
    private const int MIIM_FTYPE = 0x00000100;
    private const int MFT_SEPARATOR = 0x00000800;

    private const uint CLSCTX_ALL = 0x17;
    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;

    private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid IID_IContextMenu = new("000214e4-0000-0000-c000-000000000046");
    private static readonly Guid IID_IShellFolder = new("000214e6-0000-0000-c000-000000000046");
    private static readonly Guid IID_IShellView = new("000214e3-0000-0000-c000-000000000046");
    private static readonly Guid BHID_SFUIObject = new("3981e225-f559-11d3-8e3a-00c04f6837d5");

    private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid IID_IShellWindows = new("85CB6900-4D95-11CF-960C-0080C7F4EE85");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");

    public static IReadOnlyList<ShellMenuSnapshotNode> ReadItem(string path, bool extendedVerbs)
    {
        var iidItem = IID_IShellItem;
        var bhid = BHID_SFUIObject;
        var iidCtx = IID_IContextMenu;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref iidItem, out var item);
        try
        {
            item.BindToHandler(IntPtr.Zero, ref bhid, ref iidCtx, out var ctxObj);
            var ctx = (IContextMenu)ctxObj;
            try
            {
                return BuildFromContextMenu(ctx, extendedVerbs);
            }
            finally
            {
                SafeRelease(ctxObj);
            }
        }
        finally
        {
            SafeRelease(item);
        }
    }

    public static IReadOnlyList<ShellMenuSnapshotNode>? ReadBackground(string? folderPath, bool extendedVerbs)
    {
        var view = string.IsNullOrEmpty(folderPath)
            ? GetDesktopView()
            : GetFolderBackgroundView(folderPath);
        if (view is null) return null;

        try
        {
            var iidCtx = IID_IContextMenu;
            view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref iidCtx, out var ctxObj);
            if (ctxObj is not IContextMenu ctx) return null;
            try
            {
                return BuildFromContextMenu(ctx, extendedVerbs);
            }
            finally
            {
                SafeRelease(ctxObj);
            }
        }
        finally
        {
            SafeRelease(view);
        }
    }

    private static IShellView? GetFolderBackgroundView(string folderPath)
    {
        var iidFolder = IID_IShellFolder;
        var iidView = IID_IShellView;

        SHGetDesktopFolder(out var desktop);
        try
        {
            SHParseDisplayName(folderPath, IntPtr.Zero, out var pidl, 0, out _);
            if (pidl == IntPtr.Zero) return null;

            object folderObj;
            try
            {
                desktop.BindToObject(pidl, IntPtr.Zero, ref iidFolder, out folderObj);
            }
            finally
            {
                CoTaskMemFree(pidl);
            }

            if (folderObj is not IShellFolder folder) return null;
            try
            {
                folder.CreateViewObject(IntPtr.Zero, ref iidView, out var viewObj);
                return viewObj as IShellView;
            }
            finally
            {
                SafeRelease(folderObj);
            }
        }
        finally
        {
            SafeRelease(desktop);
        }
    }

    private static IShellView? GetDesktopView()
    {
        var clsid = CLSID_ShellWindows;
        var iidSw = IID_IShellWindows;
        var hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_ALL, ref iidSw, out var swObj);
        if (hr < 0 || swObj is not IShellWindows shellWindows) return null;

        var emptyLoc = Marshal.AllocHGlobal(24);
        var emptyRoot = Marshal.AllocHGlobal(24);
        try
        {
            for (var i = 0; i < 24; i++)
            {
                Marshal.WriteByte(emptyLoc, i, 0);
                Marshal.WriteByte(emptyRoot, i, 0);
            }

            shellWindows.FindWindowSW(emptyLoc, emptyRoot, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH, out var dispatch);
            if (dispatch is not IShellServiceProvider provider) return null;
            try
            {
                var sid = SID_STopLevelBrowser;
                var iidBrowser = IID_IShellBrowser;
                provider.QueryService(ref sid, ref iidBrowser, out var browserObj);
                if (browserObj is not IShellBrowser browser) return null;
                try
                {
                    browser.QueryActiveShellView(out var view);
                    return view;
                }
                finally
                {
                    SafeRelease(browserObj);
                }
            }
            finally
            {
                SafeRelease(dispatch);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(emptyLoc);
            Marshal.FreeHGlobal(emptyRoot);
            SafeRelease(swObj);
        }
    }

    private static IReadOnlyList<ShellMenuSnapshotNode> BuildFromContextMenu(IContextMenu ctx, bool extendedVerbs)
    {
        var hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero) throw new InvalidOperationException("CreatePopupMenu 失败。");
        try
        {
            var flags = CMF_CANRENAME | (extendedVerbs ? CMF_EXTENDEDVERBS : 0u);
            var hr = ctx.QueryContextMenu(hMenu, 0, IdCmdFirst, IdCmdLast, flags);
            var maxCmdOffset = hr >= 0 ? (hr & 0xFFFF) : 0;
            return WalkMenu(ctx, hMenu, depth: 0, maxCmdOffset);
        }
        finally
        {
            DestroyMenu(hMenu);
        }
    }

    private static IReadOnlyList<ShellMenuSnapshotNode> WalkMenu(IContextMenu ctx, IntPtr menu, int depth, int maxCmdOffset)
    {
        var nodes = new List<ShellMenuSnapshotNode>();
        if (depth > 3) return nodes;

        var count = GetMenuItemCount(menu);
        for (var i = 0; i < count; i++)
        {
            var info = new MENUITEMINFO
            {
                cbSize = Marshal.SizeOf<MENUITEMINFO>(),
                fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_SUBMENU,
            };
            if (!GetMenuItemInfo(menu, (uint)i, true, ref info)) continue;

            if ((info.fType & MFT_SEPARATOR) != 0)
            {
                nodes.Add(new ShellMenuSnapshotNode { IsSeparator = true });
                continue;
            }

            var text = new StringBuilder(512);
            GetMenuString(menu, (uint)i, text, text.Capacity, MF_BYPOSITION);

            var sub = GetSubMenu(menu, i);
            string? canonicalVerb = null;
            if (depth == 0 && sub == IntPtr.Zero && info.wID >= (int)IdCmdFirst)
            {
                var offset = info.wID - (int)IdCmdFirst;
                if (offset < maxCmdOffset)
                    canonicalVerb = TryGetCommandString(ctx, (nuint)offset, GCS_VERBW);
            }

            nodes.Add(new ShellMenuSnapshotNode
            {
                Text = text.ToString(),
                CanonicalVerb = canonicalVerb,
                IsEnabled = (info.fState & MF_GRAYED) == 0,
                IsChecked = (info.fState & MF_CHECKED) != 0,
                IsDefault = (info.fState & MF_DEFAULT) != 0,
                Icon = ReadBitmapIcon(menu, i),
                Children = sub == IntPtr.Zero ? Array.Empty<ShellMenuSnapshotNode>() : WalkMenu(ctx, sub, depth + 1, maxCmdOffset),
            });
        }
        return nodes;
    }

    private static string? TryGetCommandString(IContextMenu ctx, nuint cmdOffset, uint type)
    {
        const int bufferBytes = 1024;
        const uint maxChars = 511;
        var ptr = Marshal.AllocHGlobal(bufferBytes);
        try
        {
            for (var i = 0; i < bufferBytes; i++)
                Marshal.WriteByte(ptr, i, 0);

            var hr = ctx.GetCommandString(cmdOffset, type, IntPtr.Zero, ptr, maxChars);
            if (hr != 0) return null;
            var s = Marshal.PtrToStringUni(ptr)?.Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static ImageSource? ReadBitmapIcon(IntPtr menu, int index)
    {
        try
        {
            var info = new MENUITEMINFO
            {
                cbSize = Marshal.SizeOf<MENUITEMINFO>(),
                fMask = MIIM_BITMAP,
            };
            if (!GetMenuItemInfo(menu, (uint)index, true, ref info)) return null;
            if (info.hbmpItem == IntPtr.Zero || (long)info.hbmpItem <= 1) return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                info.hbmpItem, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
    }

    private static void SafeRelease(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            try { Marshal.ReleaseComObject(comObj); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MENUITEMINFO
    {
        public int cbSize;
        public int fMask;
        public int fType;
        public int fState;
        public int wID;
        public IntPtr hSubMenu;
        public IntPtr hbmpChecked;
        public IntPtr hbmpUnchecked;
        public IntPtr dwItemData;
        public IntPtr dwTypeData;
        public int cch;
        public IntPtr hbmpItem;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMenuItemCount(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSubMenu(IntPtr hMenu, int pos);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMenuString(IntPtr hMenu, uint id, StringBuilder text, int maxCount, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMenuItemInfo(IntPtr hMenu, uint item, bool byPosition, ref MENUITEMINFO info);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string path, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetDesktopFolder(
        [MarshalAs(UnmanagedType.Interface)] out IShellFolder folder);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(
        string name, IntPtr pbc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid clsid, IntPtr outer, uint clsContext, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellWindows
    {
        void GetTypeInfoCount(out uint count);
        void GetTypeInfo(uint typeInfo, uint lcid, out IntPtr info);
        void GetIDsOfNames(ref Guid riid,
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] names,
            uint count, uint lcid, [MarshalAs(UnmanagedType.LPArray)] int[] dispIds);
        void Invoke(int dispIdMember, ref Guid riid, uint lcid, ushort flags,
            IntPtr parameters, IntPtr result, IntPtr exceptionInfo);
        void get_Count(out int count);
        void Item(int index, [MarshalAs(UnmanagedType.Interface)] out object dispatch);
        void _NewEnum(out IntPtr enumVariant);
        void Register(IntPtr dispatch, int hwnd, int swClass, out int cookie);
        void RegisterPending(int threadId, IntPtr loc, IntPtr root, int swClass, out int cookie);
        void Revoke(int cookie);
        void OnNavigate(int cookie, IntPtr loc);
        void OnActivated(int cookie, bool active);
        void FindWindowSW(IntPtr loc, IntPtr locRoot, int swClass, out int hwnd, int options,
            [MarshalAs(UnmanagedType.Interface)] out object dispatch);
        void OnCreate(IntPtr dispatch);
        void ProcessAttachDetach(bool attach);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServiceProvider
    {
        void QueryService(ref Guid service, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(out IntPtr hwnd);
        void ContextSensitiveHelp(bool enterMode);
        void InsertMenusSB(IntPtr hmenuShared, IntPtr menuWidths);
        void SetMenuSB(IntPtr hmenuShared, IntPtr holeMenu, IntPtr hwndOwner);
        void RemoveMenusSB(IntPtr hmenuShared);
        void SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string text);
        void EnableModelessSB(bool enable);
        void TranslateAcceleratorSB(IntPtr msg, ushort id);
        void BrowseObject(IntPtr pidl, uint flags);
        void GetViewStateStream(uint mode, out IntPtr stream);
        void GetControlWindow(uint id, out IntPtr hwnd);
        void SendControlMsg(uint id, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
        void QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out IShellView view);
        void OnViewWindowActive(IntPtr view);
        void SetToolbarItems(IntPtr buttons, uint count, uint flags);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem parent);
        void GetDisplayName(uint sigdnName, out IntPtr name);
        void GetAttributes(uint mask, out uint attrs);
        void Compare(IShellItem psi, uint hint, out int order);
    }

    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name,
            out uint eaten, out IntPtr pidl, out uint attrs);
        void EnumObjects(IntPtr hwnd, uint flags, out IntPtr enumIdList);
        void BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        void CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        void CreateViewObject(IntPtr hwndOwner, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetAttributesOf(uint count, IntPtr pidls, ref uint attrs);
        void GetUIObjectOf(IntPtr hwnd, uint count, IntPtr pidls, ref Guid riid, IntPtr reserved,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetDisplayNameOf(IntPtr pidl, uint flags, out IntPtr name);
        void SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name,
            uint flags, out IntPtr newPidl);
    }

    [ComImport, Guid("000214e3-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow(out IntPtr hwnd);
        void ContextSensitiveHelp(bool enterMode);
        void TranslateAccelerator(IntPtr msg);
        void EnableModeless(bool enable);
        void UIActivate(uint state);
        void Refresh();
        void CreateViewWindow(IntPtr prevView, IntPtr settings, IntPtr rect, IntPtr hwndParent, out IntPtr hwndView);
        void DestroyViewWindow();
        void GetCurrentInfo(out IntPtr fs);
        void AddPropertySheetPages(uint reserved, IntPtr callback, IntPtr lParam);
        void SaveViewState();
        void SelectItem(IntPtr pidl, uint flags);
        void GetItemObject(uint item, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr hMenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);

        [PreserveSig]
        int InvokeCommand(IntPtr pici);

        [PreserveSig]
        int GetCommandString(nuint idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    }
}
