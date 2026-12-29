using System;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace RCMenuManager.Infrastructure.Registry;

/// <summary>
/// Enables <c>SeTakeOwnershipPrivilege</c> / <c>SeRestorePrivilege</c> on the
/// current elevated process token and grants <c>BUILTIN\Administrators</c>
/// FullControl on TrustedInstaller-owned registry keys when explicitly requested.
/// </summary>
public static class RegistryAclHelper
{
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    public static bool TryGrantAdministratorsFullControl(RegistryHive hive, string subKey, bool recursive = false)
    {
        try
        {
            EnablePrivilege("SeTakeOwnershipPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            EnablePrivilege("SeBackupPrivilege");

            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            return GrantRecursive(baseKey, subKey, adminsSid, recursive);
        }
        catch
        {
            return false;
        }
    }

    private static bool GrantRecursive(RegistryKey baseKey, string subKey, SecurityIdentifier adminsSid, bool recursive)
    {
        string[] children = Array.Empty<string>();
        try
        {
            using var ownKey = baseKey.OpenSubKey(
                subKey,
                RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.TakeOwnership);
            if (ownKey is null) return false;

            var security = ownKey.GetAccessControl(AccessControlSections.Owner);
            security.SetOwner(adminsSid);
            ownKey.SetAccessControl(security);
        }
        catch
        {
            return false;
        }

        try
        {
            using var aclKey = baseKey.OpenSubKey(
                subKey,
                RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ChangePermissions | RegistryRights.ReadKey);
            if (aclKey is null) return false;

            var security = aclKey.GetAccessControl(AccessControlSections.Access);
            security.AddAccessRule(new RegistryAccessRule(
                adminsSid,
                RegistryRights.FullControl,
                InheritanceFlags.ContainerInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            aclKey.SetAccessControl(security);

            if (recursive)
                children = aclKey.GetSubKeyNames();
        }
        catch
        {
            return false;
        }

        if (recursive)
        {
            foreach (var child in children)
            {
                var childPath = string.IsNullOrEmpty(subKey) ? child : $"{subKey}\\{child}";
                GrantRecursive(baseKey, childPath, adminsSid, recursive: true);
            }
        }

        return true;
    }

    private static bool EnablePrivilege(string privilegeName)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            return false;
        try
        {
            if (!LookupPrivilegeValue(null, privilegeName, out var luid))
                return false;
            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED,
            };
            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string? systemName, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle, bool disableAllPrivileges, ref TOKEN_PRIVILEGES newState,
        uint bufferLength, IntPtr previousState, IntPtr returnLength);
}
