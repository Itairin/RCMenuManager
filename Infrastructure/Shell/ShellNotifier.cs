using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace RCMenuManager.Infrastructure.Shell;

/// <summary>Shell change notification and non-blocking Explorer restart helper.</summary>
public static class ShellNotifier
{
    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const int SHCNF_IDLIST = 0x0000;

    public static void NotifyAssociationsChanged()
    {
        try
        {
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Best-effort notification.
        }
    }

    public static async Task<(bool Success, string? Error)> RestartExplorerAsync()
    {
        return await Task.Run(() =>
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName("explorer"))
                {
                    using (proc)
                    {
                        try { proc.Kill(); proc.WaitForExit(3000); } catch { }
                    }
                }

                // Wait briefly if explorer auto-restarted; otherwise launch it explicitly.
                if (Process.GetProcessesByName("explorer").Length == 0)
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        UseShellExecute = true,
                    });
                }
                return (true, null as string);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        });
    }

    [DllImport("shell32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
