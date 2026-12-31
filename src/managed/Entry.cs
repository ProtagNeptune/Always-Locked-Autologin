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
        var timer = Stopwatch.StartNew();
        long previous = 0, lockedSince = -1, elapsed = 0, retry = 0, deadline = 20000;
        bool attempted = false, away = false;
        int sequence = 0;
        for (;;)
        {
            long now = timer.ElapsedMilliseconds, step = now - previous;
            previous = now;
            elapsed += Math.Min(1000L, step);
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
            bool here = connection == LabSession.Active && LabSession.ConsoleId() == sid;
            if (!here || flags != 0) lockedSince = -1;
            else if (lockedSince < 0 || step > 1000) lockedSince = now;
            if (confirmed || (flags == 0 && connection == LabSession.Disconnected) ||
                (lockedSince >= 0 && now - lockedSince >= 1000))
            {
                Bench.Note("Entry released state=" + flags + " shell=" + (GetShellWindow() != IntPtr.Zero));
                return;
            }
            if (connection == LabSession.Disconnected) away = true;
            if (away && here)
            {
                away = attempted = false;
                elapsed = 0;
                deadline = 20000;
                retry = 1000;
            }
            if (n > 0 && here && flags == 1 && elapsed >= retry)
            {
                Bench.Note("Entry lock-request=" + LockWorkStation());
                retry = elapsed + 1000;
            }
            if (here && flags == 1 && elapsed >= deadline)
            {
                try
                {
                    int observed = Scope.DisconnectSequence(sid);
                    if (observed != sequence)
                    {
                        sequence = observed;
                        elapsed = retry = 0;
                        deadline = 3000;
                    }
                    else if (Scope.Automatic(sid) && !Scope.Confirmed(sid) &&
                             LabSession.State(sid, out connection) == 1 &&
                             connection == LabSession.Active && LabSession.ConsoleId() == sid)
                    {
                        if (!attempted)
                            Bench.Note("Entry disconnect=" + Bench.WTSDisconnectSession(IntPtr.Zero, sid, false));
                        else
                            Bench.Note("Entry timeout signout=" + Bench.WTSLogoffSession(IntPtr.Zero, sid, false));
                        attempted = true;
                        elapsed = retry = 0;
                        deadline = 3000;
                    }
                }
                catch (Exception)
                {
                    // Retry the lookup. Never release the shell on a registry error.
                }
            }
            Thread.Sleep(65);
        }
    }
}
