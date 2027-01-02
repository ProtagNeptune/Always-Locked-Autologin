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
    public const int Active = 0, Connected = 1, Disconnected = 4;

    public static int State(int sid, out int connection, bool requireVacant = false)
    {
        connection = -1;
        IntPtr p;
        int len;
        if (sid <= 0 || !WTSQuerySessionInformation(IntPtr.Zero, sid, 25, out p, out len))
            return -1;
        try { return ReadState(p, len, sid, out connection, requireVacant); }
        finally { if (p != IntPtr.Zero) WTSFreeMemory(p); }
    }

    internal static int ReadState(IntPtr data, int bytes, int session, out int connection,
                                  bool requireVacant = false)
    {
        connection = -1;
        // WTSINFOEXW level 1, aligned union at offset 8.
        if (data == IntPtr.Zero || bytes < 20 || Marshal.ReadInt32(data) != 1 ||
            Marshal.ReadInt32(data, 8) != session)
            return -2;
        // The separate WTSUserName lookup can predate a change of user.
        // Require an empty name in the same record as the lock and connection
        // flags for approval only. Recovery must still see occupied sessions.
        const int userOffset = 20 + 33 * 2; // WinStationName[32 + 1] WCHARs
        const int userEnd = userOffset + 21 * 2; // UserName[20 + 1] WCHARs
        if (requireVacant && (bytes < userEnd || Marshal.ReadInt16(data, userOffset) != 0))
            return -2;
        connection = Marshal.ReadInt32(data, 12);
        return Marshal.ReadInt32(data, 16);
    }

    [DllImport("kernel32.dll")]
    static extern int WTSGetActiveConsoleSessionId();

    public static int ConsoleId()
    {
        return WTSGetActiveConsoleSessionId();
    }

    // WTSUserName is a UTF-16 string. Missing data is not evidence that
    // the console is vacant. Accept exactly one terminator for that case.
    internal static string ReadName(IntPtr data, int bytes)
    {
        if (data == IntPtr.Zero || bytes < 2 || (bytes & 1) != 0 ||
            Marshal.ReadInt16(data, bytes - 2) != 0)
            return null;
        string name = Marshal.PtrToStringUni(data, bytes / 2 - 1);
        return name.IndexOf('\0') < 0 ? name : null;
    }

    public static string ConsoleUser(int id)
    {
        IntPtr p;
        int n;
        if (id <= 0 || !WTSQuerySessionInformation(IntPtr.Zero, id, 5, out p, out n))
            return "unknown";
        try
        {
            string name = ReadName(p, n);
            if (name == null) return "unknown";
            if (name.Length == 0) return "empty";
            // Compare identifiers even after a rename. Keep the existing
            // role label in serial logs without recording the real name.
            if (!File.Exists(Bench.Root + "TestSid")) return "other";
            var user = new NTAccount(Environment.MachineName, name);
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
            if (p != IntPtr.Zero) WTSFreeMemory(p);
        }
    }
}
