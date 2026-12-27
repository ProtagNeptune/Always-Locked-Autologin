using System;
using System.Runtime.InteropServices;

public static class LabSession
{
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int session, int cls, out IntPtr data,
                                                  out int len);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr data);

    public static int State(int sid)
    {
        IntPtr p;
        int len;
        if (!WTSQuerySessionInformation(IntPtr.Zero, sid, 25, out p, out len))
            return -1;
        try
        {
            return len > 20 && Marshal.ReadInt32(p) == 1 ? Marshal.ReadInt32(p, 16) : -2;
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
            return Marshal.PtrToStringUni(p) == "LabSeat" ? "LabSeat" : "other";
        }
        finally
        {
            WTSFreeMemory(p);
        }
    }
}
