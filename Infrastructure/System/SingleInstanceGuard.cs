using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace RCMenuManager.Infrastructure.Platform;

/// <summary>
/// Ensures a single running instance per user session. Respects <c>--relaunch-pid=</c>
/// during UAC elevation restart so the elevated child waits cleanly for its parent
/// to exit instead of activating and closing itself.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    public const string MutexName = @"Local\RCMenuManager_SingleInstance_v1";
    public static readonly uint ActivateMessage = RegisterWindowMessage("RCMenuManager.ActivateInstance.v1");

    private Mutex? _mutex;
    private bool _ownsMutex;

    public bool TryAcquire(string[] args)
    {
        var relaunchPid = ParseRelaunchPid(args);
        if (relaunchPid is > 0)
        {
            try
            {
                using var parent = Process.GetProcessById(relaunchPid.Value);
                parent.WaitForExit(5000);
            }
            catch
            {
                // Parent already exited.
            }
        }

        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (createdNew)
        {
            _ownsMutex = true;
            return true;
        }

        // Wait briefly in case the previous instance is shutting down right now.
        if (relaunchPid is > 0)
        {
            try
            {
                if (_mutex.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    _ownsMutex = true;
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
                return true;
            }
        }

        BroadcastActivate();
        return false;
    }

    public static void BroadcastActivate()
    {
        try
        {
            const int HWND_BROADCAST = 0xFFFF;
            PostMessage(new IntPtr(HWND_BROADCAST), ActivateMessage, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Ignore broadcast failures.
        }
    }

    private static int? ParseRelaunchPid(string[] args)
    {
        foreach (var a in args)
        {
            if (a.StartsWith("--relaunch-pid=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(a["--relaunch-pid=".Length..], out var pid))
            {
                return pid;
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (_mutex is not null)
        {
            if (_ownsMutex)
            {
                try { _mutex.ReleaseMutex(); } catch { }
            }
            _mutex.Dispose();
            _mutex = null;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
