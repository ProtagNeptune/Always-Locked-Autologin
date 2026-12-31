// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Forms;

class Entry
{
    [DllImport("user32.dll")]
    static extern bool LockWorkStation();
    [DllImport("user32.dll")]
    static extern IntPtr GetShellWindow();

    sealed class UnlockWindow : NativeWindow, IDisposable
    {
        [DllImport("wtsapi32.dll")]
        static extern bool WTSRegisterSessionNotification(IntPtr window, int flags);
        [DllImport("wtsapi32.dll")]
        static extern bool WTSUnRegisterSessionNotification(IntPtr window);

        readonly int session;
        bool registered, unlock;

        internal UnlockWindow(int sid)
        {
            session = sid;
            try
            {
                CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
                registered = WTSRegisterSessionNotification(Handle, 0);
            }
            catch (Exception e)
            {
                Bench.Note("Entry notification error=" + e.GetType().Name);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02B1 && m.WParam == new IntPtr(8) && m.LParam == new IntPtr(session))
                unlock = true; // WM_WTSSESSION_CHANGE, WTS_SESSION_UNLOCK
            base.WndProc(ref m);
        }

        internal bool TakeUnlock()
        {
            if (!registered) return false;
            Application.DoEvents();
            bool result = unlock;
            unlock = false;
            return result;
        }

        public void Dispose()
        {
            if (registered) WTSUnRegisterSessionNotification(Handle);
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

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
        using (var window = new UnlockWindow(sid))
            WaitForLock(sid, n, window);
    }

    static bool OnConsole(int sid, int connection, int flags, ref bool away, ref bool sawTransition)
    {
        int console = LabSession.ConsoleId();
        bool here = connection == LabSession.Active && console == sid;
        if (connection == LabSession.Disconnected || (here && flags == 0))
            away = sawTransition = true;
        if (console >= 0 && console != sid) away = true;
        return here;
    }

    static void WaitForLock(int sid, int n, UnlockWindow window)
    {
        var timer = Stopwatch.StartNew();
        long previous = 0, lockedSince = -1, elapsed = 0, retry = 0, deadline = 20000;
        bool attempted = false, away = false;
        bool sawTransition = false, returning = false;
        int sequence = 0;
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
            if (window.TakeUnlock() && sawTransition) returning = true;
            int connection;
            int flags = LabSession.State(sid, out connection);
            bool here = OnConsole(sid, connection, flags, ref away, ref sawTransition);
            long now = timer.ElapsedMilliseconds, step = now - previous;
            previous = now;
            elapsed += Math.Min(1000L, step);
            if (here && flags == 0)
            {
                if (lockedSince < 0 || step > 1000) lockedSince = now;
            }
            else lockedSince = -1;
            if (confirmed || (returning && here && flags == 1) ||
                (flags == 0 && connection == LabSession.Disconnected) ||
                (lockedSince >= 0 && now - lockedSince >= 1000))
            {
                Bench.Note("Entry released state=" + flags + " shell=" + (GetShellWindow() != IntPtr.Zero));
                return;
            }
            if (away && here && flags == 1)
            {
                away = attempted = false;
                previous = timer.ElapsedMilliseconds;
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
                        previous = timer.ElapsedMilliseconds;
                        elapsed = retry = 0;
                        deadline = 3000;
                    }
                    else if (Scope.Automatic(sid) && !Scope.Confirmed(sid))
                    {
                        flags = LabSession.State(sid, out connection);
                        if (OnConsole(sid, connection, flags, ref away, ref sawTransition) && flags == 1)
                        {
                            if (!attempted)
                                Bench.Note("Entry disconnect=" + Bench.WTSDisconnectSession(IntPtr.Zero, sid, false));
                            else
                                Bench.Note("Entry timeout signout=" + Bench.WTSLogoffSession(IntPtr.Zero, sid, false));
                            previous = timer.ElapsedMilliseconds;
                            attempted = true;
                            elapsed = retry = 0;
                            deadline = 3000;
                        }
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
