// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.Security.Principal;
using System.Runtime.InteropServices;

public static class LabSession
{
    public static bool IsTarget()
    {
        using (var user = WindowsIdentity.GetCurrent())
            return user.User.Value == File.ReadAllText(Bench.Root + "TestSid", System.Text.Encoding.Unicode);
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int session, int cls, out IntPtr data,
                                                  out int len);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr data);

    public static int State(int sid)
    {
        int connection;
        return State(sid, out connection);
    }

    // Sample both fields together. A disconnected session can still report
    // unlocked for several seconds after the console has moved elsewhere.
    public const int Active = 0, Disconnected = 4;

    public static int State(int sid, out int connection)
    {
        connection = -1;
        IntPtr p;
        int len;
        if (sid <= 0 || !WTSQuerySessionInformation(IntPtr.Zero, sid, 25, out p, out len))
            return -1;
        try
        {
            // WTSINFOEXW level 1, aligned union at offset 8.
            if (len < 20 || Marshal.ReadInt32(p) != 1 || Marshal.ReadInt32(p, 8) != sid)
                return -2;
            connection = Marshal.ReadInt32(p, 12);
            return Marshal.ReadInt32(p, 16);
        }
        finally
        {
            WTSFreeMemory(p);
        }
    }

    [DllImport("kernel32.dll")]
    static extern int WTSGetActiveConsoleSessionId();

    public static int ConsoleId()
    {
        return WTSGetActiveConsoleSessionId();
    }

    public static string ConsoleUser(int id)
    {
        IntPtr p;
        int n;
        if (id < 0 || !WTSQuerySessionInformation(IntPtr.Zero, id, 5, out p, out n))
            return "unknown";
        try
        {
            if (n <= 2)
                return "empty";
            // Compare identifiers even after a rename. Keep the existing
            // role label in serial logs without recording the real name.
            if (!File.Exists(Bench.Root + "TestSid")) return "other";
            var user = new NTAccount(Environment.MachineName, Marshal.PtrToStringUni(p));
            string target = File.ReadAllText(Bench.Root + "TestSid", System.Text.Encoding.Unicode);
            return user.Translate(typeof(SecurityIdentifier)).Value == target ? "LabSeat" : "other";
        }
        catch (IdentityNotMappedException)
        {
            return "unknown";
        }
        catch (IOException)
        {
            return "unknown";
        }
        finally
        {
            WTSFreeMemory(p);
        }
    }
}
