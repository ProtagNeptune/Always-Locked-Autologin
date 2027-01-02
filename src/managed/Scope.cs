// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

static class Scope
{
    // All clients (including 32-bit programs) must see the provider's 64-bit view.
    const string Prefix = @"SOFTWARE\HomeRecoveryLab\Auto";
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegOpenKeyEx(IntPtr root, string name, int options, int access,
                                   out SafeRegistryHandle result);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegQueryValueEx(SafeRegistryHandle key, string name, IntPtr reserved,
                                      out int type, out int value, ref int size);

    public static bool Automatic(int sid)
    {
        if (sid <= 0)
            throw new ArgumentOutOfRangeException("sid");
        // The Framework Handle property on a base key opens it for write.
        // Pass the predefined HKLM value directly. Request only KEY_QUERY_VALUE.
        var hklm = new IntPtr(unchecked((int)0x80000002));
        SafeRegistryHandle key;
        int rc = RegOpenKeyEx(hklm, Prefix + sid, 0, 0x101, out key);
        using (key)
        {
            if (rc == 0)
            {
                int type, value, size = 4;
                int cr = RegQueryValueEx(key, "Cancelled", IntPtr.Zero, out type, out value, ref size);
                if (cr == 0 && type == 4 && size == 4 && value == 1)
                    return false;
                if (cr == 1018)
                    return false;
                if (cr != 0 && cr != 2)
                    throw new IOException("Session lookup failed " + cr);
                return true;
            }
            if (rc == 2 || rc == 3 || rc == 1018)
                return false;
            throw new IOException("Session lookup failed " + rc);
        }
    }

    public static bool Confirmed(int sid)
    {
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)) using (
            var key = root.OpenSubKey(Prefix + sid))
        {
            return key != null && Object.Equals(key.GetValue("Confirmed"), 1);
        }
    }

    public static void Confirm(int sid)
    {
        Set(sid, "Confirmed", 1);
    }

    // Only the service writes the attempt record. An odd sequence means
    // a disconnect call is in progress, an even one that it returned.
    public static int DisconnectSequence(int sid)
    {
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = root.OpenSubKey(Prefix + sid))
        {
            if (key == null) throw new IOException("No automatic sign-in");
            return (int)key.GetValue("WatchDisconnect", 0);
        }
    }

    public static void Set(int sid, string name, int value)
    {
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)) using (
            var key = root.OpenSubKey(Prefix + sid, true))
        {
            if (key == null)
                throw new IOException("No automatic sign-in");
            key.SetValue(name, value, RegistryValueKind.DWord);
        }
    }

    public static void End(int sid)
    {
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            root.DeleteSubKey(Prefix + sid, false);
    }
}
