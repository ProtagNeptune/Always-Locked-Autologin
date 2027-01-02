// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.IO.Ports;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

class InputTest
{
    const string LabPath = @"C:\Program Files\ArsoLab\";

    static string Access(FileAccess access)
    {
        try
        {
#if OWNER_TRIAL
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                       @"Always Locked Autologin\seat.bin");
#else
            string path = LabPath + @"Store\seat.bin";
#endif
            using (File.Open(path, FileMode.Open, access, FileShare.Read))
                return "allowed";
        }
        catch (UnauthorizedAccessException) { return "denied"; }
        catch (Exception) { return "unknown"; }
    }

    static string ScopeProbe()
    {
        try
        {
            // Check a public one-byte fixture, never the credential.
            byte[] sample = File.ReadAllBytes(LabPath + "scope.bin");
            try
            {
                ProtectedData.Unprotect(sample, null, DataProtectionScope.CurrentUser);
                return "allowed";
            }
            catch (CryptographicException) { return "denied"; }
        }
        catch (Exception) { return "unknown"; }
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int session, int cls, out IntPtr data,
                                                  out int len);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr data);

    [DllImport("user32.dll")]
    static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")]
    static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder buffer, int bytes,
                                                out int n);

    internal static int State()
    {
        IntPtr p;
        int len;
        if (!WTSQuerySessionInformation(IntPtr.Zero, -1, 25, out p, out len))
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

    internal static string Desktop()
    {
        var desk = OpenInputDesktop(0, false, 1);
        if (desk == IntPtr.Zero)
            return "unavailable";
        try
        {
            var s = new StringBuilder(160);
            int n;
            return GetUserObjectInformation(desk, 2, s, 320, out n) ? s.ToString() : "unknown";
        }
        finally
        {
            CloseDesktop(desk);
        }
    }

    static string Now()
    {
        return DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff");
    }

    static void Report(string mode, string lines)
    {
        try
        {
            File.AppendAllText(@"C:\Lab\" + mode + ".txt", lines + Environment.NewLine);
        }
        catch
        {
        }
        for (int i = 0; i < 15; i++)
        {
            try
            {
                using (SerialPort port = new SerialPort("COM1", 9600))
                {
                    port.WriteTimeout = 1500;
                    port.Open();
                    port.WriteLine(lines);
                    return;
                }
            }
            catch
            {
                Thread.Sleep(190);
            }
        }
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, StringBuilder buf, int len);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool GetGUIThreadInfo(uint thread, ref GUI info);

    [StructLayout(LayoutKind.Sequential)]
    struct GUI
    {
        public int size, flags;
        public IntPtr active, focus, capture, owner, moving, caret;
        public int left, top, right, bottom;
    }

    static string Inspect()
    {
        IntPtr fg = GetForegroundWindow();
        var b = new StringBuilder(160);
        if (fg != IntPtr.Zero)
            GetClassName(fg, b, b.Capacity);
        GUI info = new GUI();
        info.size = Marshal.SizeOf(typeof(GUI));
        bool ok = GetGUIThreadInfo(0, ref info);
        bool run = IsWindowVisible(FindWindow("#32770", "Ex\u00e9cuter")) ||
                   IsWindowVisible(FindWindow("#32770", "Run"));
        return " shell=" + (GetShellWindow() != IntPtr.Zero) +
               " fg=" + (b.Length == 0 ? "none" : b.ToString()) + " run=" + run +
               " menu=" + (ok ? ((info.flags & 20) != 0).ToString() : "unknown");
    }

    static void Main(string[] args)
    {
        if (!(String.Equals(Environment.MachineName, "HomeLab", StringComparison.OrdinalIgnoreCase) ||
              String.Equals(Environment.MachineName, "DeskTrial", StringComparison.OrdinalIgnoreCase)) ||
            args.Length != 1 || !File.Exists(Bench.Root + "TestSid") || !LabSession.IsTarget())
            return;
        string mode = args[0];
        if (mode != "run" && mode != "startup" && mode != "probe")
            return;
        int state = State();
        string label = mode.ToUpperInvariant();
        int sid = Process.GetCurrentProcess().SessionId;
        string identity = " app=" + label + " sid=" + sid +
                          " born=" + Process.GetCurrentProcess().StartTime.Ticks;
        int pid = Process.GetCurrentProcess().Id;
        Report(mode, Now() + " " + label + " state=" + state + " pid=" + pid + identity + Inspect() +
                         " explorer=" + (Process.GetProcessesByName("explorer").Length > 0));
        if (mode == "startup")
            Report(mode, Now() + " VAULT sid=" + sid + " read=" + Access(FileAccess.Read) +
                         " write=" + Access(FileAccess.Write) + " sample=" + ScopeProbe());
        if (mode == "probe")
            return;
#if LAB_KEY_LISTENER
        if (mode == "startup")
            KeyListener.Start(line => Report("keys", line));
#endif
        bool found = false;
        int first = state;
        for (int i = 0; i < 4200; i++)
        {
            Thread.Sleep(100);
            int next = State();
            if (mode == "startup" && !found && i % 20 == 0)
            {
                foreach (var app in Process.GetProcessesByName("T3 Code (Beta)"))
                {
                    try
                    {
                        if (!found && app.SessionId == Process.GetCurrentProcess().SessionId &&
                            app.MainWindowHandle != IntPtr.Zero)
                        {
                            found = true;
                            Report(mode,
                                   Now() + " T3-WINDOW state=" + next + " pid=" + app.Id + " app=STARTUP");
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        app.Dispose();
                    }
                }
            }
            if (next != state || i == 100 || i == 350 || i == 900)
            {
                Report(mode, Now() + " FOLLOW state=" + next + " pid=" + pid + identity + Inspect());
                if (first == 0 && next == 1)
                    return;
                state = next;
            }
        }
    }
}
