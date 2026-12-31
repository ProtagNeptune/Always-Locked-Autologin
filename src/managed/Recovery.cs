// SPDX-License-Identifier: GPL-2.0-or-later
using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;

// Safe Mode can lack WMI and the Server service. Never start or enable
// either of them for removal. Verify the service command before deletion.
internal static class Recovery
{
    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll")]
    static extern uint GetSystemFirmwareTable(uint provider, uint id, [Out] byte[] data, uint length);

    internal static bool SafeMode { get { return GetSystemMetrics(67) != 0; } } // SM_CLEANBOOT

    internal static bool HasLabFirmware()
    {
        return HasFirmwareString("QemuLabEB922571");
    }

    internal static bool HasFirmwareString(string expected)
    {
        const uint rawSmbios = 0x52534D42;
        var data = new byte[65536];
        uint size = GetSystemFirmwareTable(rawSmbios, 0, data, (uint)data.Length);
        if (size == 0 || size > data.Length) return false;
        foreach (string value in Encoding.ASCII.GetString(data, 0, (int)size).Split('\0'))
            if (value == expected) return true;
        return false;
    }

    internal static string ResolveLocalUser(string sid)
    {
        string name;
        try { name = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
        catch (IdentityNotMappedException) { return null; }
        string prefix = Environment.MachineName + "\\";
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected account is no longer local.");
        return name.Substring(prefix.Length);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenSCManager(string host, string db, int access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenService(IntPtr scm, string name, int access);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool DeleteService(IntPtr service);
    [DllImport("advapi32.dll")]
    static extern bool CloseServiceHandle(IntPtr handle);

    internal static void DeleteStoppedService(string name, string command)
    {
        const int connect = 1, delete = 0x10000, missing = 1060;
        IntPtr scm = OpenSCManager(null, null, connect);
        if (scm == IntPtr.Zero) throw new Win32Exception();
        IntPtr handle = IntPtr.Zero;
        try
        {
            handle = OpenService(scm, name, delete);
            if (handle == IntPtr.Zero)
            {
                int code = Marshal.GetLastWin32Error();
                if (code == missing) return;
                throw new Win32Exception(code);
            }
            using (var config = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name))
            using (var service = new ServiceController(name))
            {
                if (config == null || (string)config.GetValue("ImagePath") != command ||
                    service.Status != ServiceControllerStatus.Stopped)
                    throw new InvalidOperationException("Cannot verify the stopped service.");
                if (!DeleteService(handle)) throw new Win32Exception();
            }
        }
        finally
        {
            if (handle != IntPtr.Zero) CloseServiceHandle(handle);
            CloseServiceHandle(scm);
        }
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetShareDel(string server, string share, int reserved);

    internal static void RemoveShare(string folder)
    {
        const string shares = @"SYSTEM\CurrentControlSet\Services\LanmanServer\Shares";
        const string name = "NETLOGON";
        using (var key = Registry.LocalMachine.OpenSubKey(shares, true))
        {
            if (key == null || key.GetValue(name) == null) return;
            var settings = key.GetValue(name) as string[];
            if (settings == null || !Array.Exists(settings, s =>
                    String.Equals(s, "Path=" + folder, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The NETLOGON share has changed. Check its location.");
            using (var server = new ServiceController("LanmanServer"))
            {
                if (server.Status == ServiceControllerStatus.Running)
                {
                    int result = NetShareDel(null, name, 0);
                    if (result != 0) throw new Win32Exception(result);
                    return;
                }
                if (server.Status != ServiceControllerStatus.Stopped)
                    throw new InvalidOperationException("The Server service is changing state. Retry removal.");
            }
            // With Server stopped only the saved share definition remains.
            using (var security = key.OpenSubKey("Security", true))
                if (security != null) security.DeleteValue(name, false);
            key.DeleteValue(name);
        }
    }
}
