using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace RCMenuManager.Infrastructure.Shell;

public sealed record ShortcutInfo(string TargetPath, string Arguments, string IconLocation, int IconIndex);

/// <summary>
/// Pure COM <c>IShellLinkW</c> + <c>IPersistFile</c> reader/writer for <c>.lnk</c>
/// files in the SendTo folder (zero PowerShell / WScript.Shell dependency).
/// </summary>
public static class ShellShortcutHelper
{
    private const uint STGM_READ = 0;

    public static ShortcutInfo? Read(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return null;
        object? comObj = null;
        try
        {
            comObj = new ShellLink();
            var persist = (IPersistFile)comObj;
            persist.Load(lnkPath, STGM_READ);

            var link = (IShellLinkW)comObj;
            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);

            var args = new StringBuilder(1024);
            link.GetArguments(args, args.Capacity);

            var icon = new StringBuilder(1024);
            link.GetIconLocation(icon, icon.Capacity, out var iconIndex);

            return new ShortcutInfo(
                target.ToString(),
                args.ToString(),
                icon.ToString(),
                iconIndex);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (comObj is not null && Marshal.IsComObject(comObj))
                Marshal.ReleaseComObject(comObj);
        }
    }

    public static void Write(string lnkPath, string targetPath, string? arguments = null, string? iconExpression = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(lnkPath))!);
        object? comObj = null;
        try
        {
            comObj = new ShellLink();
            var link = (IShellLinkW)comObj;
            link.SetPath(targetPath);
            if (!string.IsNullOrEmpty(arguments))
                link.SetArguments(arguments);

            var workDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir))
                link.SetWorkingDirectory(workDir);

            if (!string.IsNullOrWhiteSpace(iconExpression))
            {
                var (iconPath, iconIdx) = IconExtractor.ParseIconExpression(iconExpression);
                if (!string.IsNullOrEmpty(iconPath))
                    link.SetIconLocation(iconPath, iconIdx);
            }

            var persist = (IPersistFile)comObj;
            persist.Save(lnkPath, true);
        }
        finally
        {
            if (comObj is not null && Marshal.IsComObject(comObj))
                Marshal.ReleaseComObject(comObj);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
