using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;

class Entry
{
    [DllImport("user32.dll")]
    static extern bool LockWorkStation();
    [DllImport("user32.dll")]
    static extern IntPtr GetShellWindow();

    [STAThread]
    static void Main(string[] args)
    {
        if (!String.Equals(Environment.MachineName, "HomeLab", StringComparison.OrdinalIgnoreCase)) return;
        if (!LabSession.IsTarget()) return;
        int sid = Process.GetCurrentProcess().SessionId;
        int n = Bench.Trial();
        if (File.Exists(Bench.Root + "direct.lnk") && !File.Exists(Bench.Root + "owner"))
            PrepareLegacyShortcut();
        Run(sid, n);
    }

    static void PrepareLegacyShortcut()
    {
        try
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup,
                                                   Environment.SpecialFolderOption.Create);
            if (String.IsNullOrEmpty(folder))
                throw new IOException("No Startup folder");
            string p = Path.Combine(folder, "T3 Code.lnk");
            if (!File.Exists(p) && File.Exists(Bench.Root + "direct.lnk"))
                File.Copy(Bench.Root + "direct.lnk", p);
            Bench.Note("Entry shortcut=" + File.Exists(p) +
                       " bytes=" + (File.Exists(p) ? new FileInfo(p).Length : 0));
        }
        catch (Exception e)
        {
            Bench.Note("Entry shortcut-error=" + e.GetType().Name);
        }
    }

    static void Run(int sid, int n)
    {
        Bench.Note("Entry begin n=" + n + " state=" + LabSession.State(sid) +
                   " shell=" + (GetShellWindow() != IntPtr.Zero));
        try
        {
            if (!Scope.Automatic(sid))
            {
                Bench.Note("Entry route=manual sid=" + sid + " n=" + n);
                return;
            }
            Bench.Note("Entry route=automatic sid=" + sid + " n=" + n);
        }
        catch (Exception e)
        {
            Bench.Note("Entry route=unknown sid=" + sid + " " + e.GetType().Name);
        }
        if (n > 0 && LabSession.State(sid) == 1)
            Bench.Note("Entry lock-request=" + LockWorkStation());
        var timer = Stopwatch.StartNew();
        bool attempted = false;
        for (;;)
        {
            bool confirmed = false;
            try
            {
                confirmed = Scope.Confirmed(sid);
            }
            catch (Exception)
            {
            }
            int connection;
            int flags = LabSession.State(sid, out connection);
            if (connection == LabSession.Disconnected) attempted = false;
            if (flags == 0 && (confirmed || connection == LabSession.Disconnected))
            {
                Bench.Note("Entry released state=0 shell=" + (GetShellWindow() != IntPtr.Zero));
                return;
            }
            if (timer.ElapsedMilliseconds >= (attempted ? 3000 : 20000))
            {
                if (flags == 1 && connection == LabSession.Active && !confirmed &&
                    Scope.Automatic(sid) && !Scope.Confirmed(sid) &&
                    LabSession.State(sid, out connection) == 1 &&
                    connection == LabSession.Active && LabSession.ConsoleId() == sid)
                {
                    if (!attempted)
                        Bench.Note("Entry disconnect=" + Bench.WTSDisconnectSession(IntPtr.Zero, sid, false));
                    else
                        Bench.Note("Entry timeout signout=" + Bench.WTSLogoffSession(IntPtr.Zero, sid, false));
                    attempted = true;
                    timer.Restart();
                }
            }
            Thread.Sleep(65);
        }
    }
}
