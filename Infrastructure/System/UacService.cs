using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace RCMenuManager.Infrastructure.Platform;

public static class UacService
{
    private const uint WM_DROPFILES = 0x0233;
    private const uint WM_COPYDATA = 0x004A;
    private const uint WM_COPYGLOBALDATA = 0x0049;
    private const uint MSGFLT_ALLOW = 1;

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool RelaunchAsAdmin(string arguments)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return false;

        var pid = Environment.ProcessId;
        var fullArgs = string.IsNullOrWhiteSpace(arguments)
            ? $"--relaunch-pid={pid}"
            : $"{arguments} --relaunch-pid={pid}";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = fullArgs,
                Verb = "runas",
                UseShellExecute = true,
            };
            return Process.Start(psi) is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Allows Explorer (medium integrity) to drop files onto an elevated window
    /// by permitting <c>WM_DROPFILES</c> / <c>WM_COPYDATA</c> / <c>WM_COPYGLOBALDATA</c>.
    /// </summary>
    public static void AllowElevatedDragDrop(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            ChangeWindowMessageFilterEx(hwnd, WM_DROPFILES, MSGFLT_ALLOW, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, WM_COPYGLOBALDATA, MSGFLT_ALLOW, IntPtr.Zero);
            DragAcceptFiles(hwnd, true);
        }
        catch
        {
            // Non-fatal fallback: toolbar file/folder picker remains available.
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ChangeWindowMessageFilterEx(
        IntPtr hwnd, uint message, uint action, IntPtr changeFilterStruct);

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);
}
