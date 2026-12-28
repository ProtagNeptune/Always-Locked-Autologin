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
#if OWNER_TRIAL
        if (!File.Exists(Bench.Root + "installed") || !File.Exists(Bench.Root + "journal")) return;
#else
        if (!String.Equals(Environment.MachineName, "HomeLab", StringComparison.OrdinalIgnoreCase)) return;
#endif
        if (!LabSession.IsTarget()) return;
        int sid = Process.GetCurrentProcess().SessionId;
#if OWNER_TRIAL
        if (args.Length != 0)
        {
            if (args.Length == 1 && args[0] == "--pause") DesktopNotice.ShowWhenReady(sid);
            return;
        }
#endif
        int n = Bench.Trial();
#if !OWNER_TRIAL
        if (File.Exists(Bench.Root + "direct.lnk") && !File.Exists(Bench.Root + "owner"))
            PrepareLegacyShortcut();
#endif
        Run(sid, n);
    }

#if !OWNER_TRIAL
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

#endif
    static void Run(int sid, int n)
    {
        Bench.Note("Entry begin n=" + n + " state=" + LabSession.State(sid) +
                   " shell=" + (GetShellWindow() != IntPtr.Zero));
        try
        {
            if (!Scope.Automatic(sid))
            {
                Bench.Note("Entry route=manual sid=" + sid + " n=" + n);
#if OWNER_TRIAL
                // The synchronous logon script must return before Explorer starts.
                // A notification failure must never enter the lock or logoff path.
                try { DesktopNotice.StartIfPaused(); }
                catch (Exception) { }
#endif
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
            if (confirmed && LabSession.State(sid) == 0)
            {
                Bench.Note("Entry released state=0 shell=" + (GetShellWindow() != IntPtr.Zero));
                return;
            }
            if (timer.ElapsedMilliseconds >= 20000)
            {
                Bench.Note("Entry timeout signout=" + Bench.WTSLogoffSession(IntPtr.Zero, sid, false));
                timer.Restart();
            }
            Thread.Sleep(65);
        }
    }
}
