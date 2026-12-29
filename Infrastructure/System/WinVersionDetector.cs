using System;
using Microsoft.Win32;

namespace RCMenuManager.Infrastructure.Platform;

public sealed class WinVersionDetector
{
    public int BuildNumber { get; }
    public string ProductName { get; }
    public bool IsWindows11 => BuildNumber >= 22000;

    public WinVersionDetector()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var buildStr = key?.GetValue("CurrentBuildNumber") as string
                ?? key?.GetValue("CurrentBuild") as string;
            BuildNumber = int.TryParse(buildStr, out var b) ? b : Environment.OSVersion.Version.Build;
            var rawName = key?.GetValue("ProductName") as string ?? "Windows";
            ProductName = IsWindows11 && rawName.Contains("Windows 10", StringComparison.OrdinalIgnoreCase)
                ? rawName.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase)
                : rawName;
        }
        catch
        {
            BuildNumber = Environment.OSVersion.Version.Build;
            ProductName = IsWindows11 ? "Windows 11" : "Windows 10";
        }
    }
}
