using Microsoft.Win32;
using System;
using System.IO;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.ServiceProcess;
using System.Runtime.InteropServices;
using System.Threading;

class Watch : ServiceBase
{
    public Watch()
    {
        ServiceName = "BenchWatch";
        CanHandleSessionChangeEvent = true;
        AutoLog = false;
    }

    protected override void OnStart(string[] a)
    {
        if (a.Length == 1)
        {
#if OWNER_TRIAL
            // Finish the fixed-path upgrade before SCM reports Running.
            if (a[0] == "move-store")
            {
                GuestSetup.MoveStore();
                return;
            }
#endif
            // Enrolment passes a one-time pipe identifier through the SCM.
            new Thread(() =>
            {
                try { LabVault.Seal(a[0]); }
                catch (Exception e) { Bench.Note("Seal failed " + e.GetType().Name); }
            }) { IsBackground = true }.Start();
            return;
        }
        new Thread(StartWatching) { IsBackground = true }.Start();
    }

    static volatile string notice;

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    static extern bool WTSSendMessage(IntPtr server, int session, string title, int titleBytes,
                                      string message, int bytes, int style, int timeout, out int result, bool wait);

    void StartWatching()
    {
        bool removing = false;
        try
        {
            if (Recovery.SafeMode) return;
#if !OWNER_TRIAL
            if (!Recovery.HasLabFirmware()) return;
#endif
            UpdateMode mode;
            var decision = Compatibility.Evaluate(out mode);
            if (GuestSetup.Marked("paused") || decision != Decision.Allow)
            {
                if (!GuestSetup.Marked("armed") && !GuestSetup.Marked("paused")) return;
#if !OWNER_TRIAL
                notice = (decision == Decision.Unknown ? "Windows version or settings could not be verified."
                                                       : "Windows version changed.") +
                         " Automatic sign-in is paused. Open Always Locked Autologin as an administrator to review or uninstall.";
#endif
                if (GuestSetup.Marked("armed"))
                    File.Move(Bench.Root + "armed", Bench.Root + "paused");
                Bench.Note("Watch version " + decision + " mode=" + mode);
#if OWNER_TRIAL
                if (decision != Decision.Remove) GuestSetup.ExpirePausedTrial();
#endif
                if (decision == Decision.Remove)
                {
                    removing = true;
                    try { GuestSetup.Remove(true); }
                    catch (GuestSetup.RemovedWithWarning warning)
                    {
                        // The service registration is already gone. There may
                        // not be a console session to receive the warning yet.
                        removing = false;
                        try { SendNotice(LabSession.ConsoleId(), warning.Message); }
                        finally { Stop(); }
                        return;
                    }
                    removing = false;
                    notice = null;
                    Bench.Note("Watch version uninstalled");
                    Stop();
                }
                return;
            }
#if OWNER_TRIAL
            try { GuestSetup.CheckRestart(Compatibility.LastBoot(), false); }
            catch (Exception e)
            {
                // Refuse this boot, but keep watching for a later Fast Startup.
                Bench.Note("Watch boot history unavailable " + e.GetType().Name);
                using (var lab = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\HomeRecoveryLab", true))
                using (lab.CreateSubKey("used.once", RegistryKeyPermissionCheck.ReadWriteSubTree,
                                        RegistryOptions.Volatile)) {}
            }
#endif
        }
        catch (Exception e)
        {
            // A failed removal can leave no desktop helper to report the error.
            if (removing)
                notice = "Automatic sign-in needs attention. Open Always Locked Autologin as an administrator to finish removal.";
            Bench.Note("Watch version error " + e.GetType().Name + " " + e.Message);
            return;
        }
        Loop();
    }

    static volatile int locked = -1, logon = -1;
    static Stopwatch timer = Stopwatch.StartNew();
    static long fastUntil = 49000;
    static readonly AutoResetEvent changed = new AutoResetEvent(false);
    static long active, previousTick;
    static long start = -1;
    static int orphanSid, orphanPid;
    static long orphanSince;

    // Only retire a pending submission after its process has gone and the
    // console stays empty. An accepted attempt no longer has this value.
    static void CheckAbandoned(int id, string user)
    {
        int pid = id > 0 && user == "empty" && logon != id ? Scope.SubmittingProcess(id) : 0;
        if (pid == 0) { orphanPid = 0; return; }
        try
        {
            using (var process = Process.GetProcessById(pid))
                if (!process.HasExited) { orphanPid = 0; return; }
        }
        catch (ArgumentException) { } // PID no longer present
        if (pid != orphanPid || id != orphanSid)
        {
            orphanSid = id;
            orphanPid = pid;
            orphanSince = active;
            return;
        }
        if (active - orphanSince >= 5000 && LabSession.ConsoleId() == id &&
            LabSession.ConsoleUser(id) == "empty" && logon != id &&
            Scope.SubmittingProcess(id) == pid && !Scope.Confirmed(id))
        {
            Scope.End(id);
            orphanPid = 0;
            Bench.Note("Watch abandoned sid=" + id);
        }
    }
    static long lastLogonUtc;
    static long bootRecord;

    // Fast Startup can preserve this service and every volatile registry key.
    // A service start establishes a baseline. A sign-out, session change or
    // wake alone must never authorise another automatic sign-in.
    static long NewHybridBoot(int id)
    {
        var q = new EventLogQuery("System", PathType.LogName,
            "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]");
        q.ReverseDirection = true;
        using (var reader = new EventLogReader(q))
        using (var ev = reader.ReadEvent())
        {
            if (ev == null || !ev.RecordId.HasValue || ev.RecordId.Value <= bootRecord)
                return 0;
            long previous = bootRecord;
            bootRecord = ev.RecordId.Value;
            int type = Convert.ToInt32(ev.Properties[0].Value);
            Bench.Note("Watch boot record=" + bootRecord + " type=" + type + " previous=" + previous);
            if (!ev.TimeCreated.HasValue)
                return 0;
            DateTime boot = ev.TimeCreated.Value.ToUniversalTime();
            if (previous == 0 || type != 1 ||
                boot.Ticks <= Interlocked.Read(ref lastLogonUtc) || boot > DateTime.UtcNow ||
                DateTime.UtcNow - boot > TimeSpan.FromMinutes(2) ||
                id <= 0 || LabSession.ConsoleId() != id || LabSession.ConsoleUser(id) != "empty" ||
                Scope.Automatic(id))
                return 0;
            return bootRecord;
        }
    }

    static void CheckRequest(int id, bool empty, ref bool verified, ref bool signedout)
    {
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var lab = root.OpenSubKey(@"SOFTWARE\HomeRecoveryLab", true))
        using (var request = lab.OpenSubKey("Check" + id, true))
        {
            if (request == null || request.GetValue("Decision") != null)
                return;
            // Return a denial promptly at a Windows-managed lock screen.
            // Only a vacant console can start a Fast Startup attempt.
            long resume = empty ? NewHybridBoot(id) : 0;
#if OWNER_TRIAL
            // Fast Startup can resume the existing service without OnStart.
            if (resume != 0 && GuestSetup.SignInMode() == 0)
            {
                GuestSetup.CheckRestart(resume, false);
                if (!Compatibility.ValidAttempt()) resume = 0;
            }
#endif
            UpdateMode mode;
            if (resume == 0 || Compatibility.Evaluate(out mode) != Decision.Allow)
            {
                request.SetValue("Decision", 0, RegistryValueKind.DWord);
                return;
            }
            // Never reopen used.once. Only this request can receive the grant.
            foreach (string flag in new[] { "a.ok", "b.ok", "c.ok", "input.ok", "lock.sent" })
                lab.DeleteSubKey(flag, false);
            locked = logon = -1;
            Interlocked.Exchange(ref start, -1);
            fastUntil = timer.ElapsedMilliseconds + 49000;
            verified = signedout = false;
            Bench.Note("Watch hybrid record=" + resume + " type=1 sid=" + id);
            if (LabSession.ConsoleId() == id && LabSession.ConsoleUser(id) == "empty" && !Scope.Automatic(id))
                request.SetValue("Decision", 1, RegistryValueKind.DWord);
        }
    }

    static void SendNotice(int sid, string message)
    {
        if (sid <= 0) return;
        int result;
        bool sent = WTSSendMessage(IntPtr.Zero, sid, GuestSetup.Title, GuestSetup.Title.Length * 2,
                                   message, message.Length * 2, 0x30, 0, out result, false);
        Bench.Note("Watch version notice=" + sent);
    }

    protected override void OnSessionChange(SessionChangeDescription d)
    {
        int sid = d.SessionId;
        int e = (int)d.Reason;
        if (e == 6)
        {
            try
            {
                Scope.End(sid);
                Bench.Note("Watch cleared sid=" + sid);
            }
            catch (Exception err)
            {
                Bench.Note("Watch cleanup " + err.GetType().Name);
            }
        }
        if (e == 5)
        {
            string message = notice;
            if (message != null)
            {
                SendNotice(sid, message);
                return;
            }
            Interlocked.Exchange(ref lastLogonUtc, DateTime.UtcNow.Ticks);
            try
            {
                if (!Scope.Automatic(sid))
                {
                    Bench.Note("Watch manual sid=" + sid);
                    return;
                }
            }
            catch (Exception err)
            {
                Bench.Note("Watch lookup " + err.GetType().Name);
                return;
            }
            logon = sid;
            Interlocked.Exchange(ref start, Interlocked.Read(ref active));
        }
        if (e == 7)
            locked = sid;
        changed.Set();
        Bench.Note("Watch WTS=" + e + " sid=" + sid + " user=" + LabSession.ConsoleUser(sid) +
                   " state=" + LabSession.State(sid));
    }

    // Reply from the watchdog loop itself. A separate responder would mask a
    // blocked watchdog. Never reuse an earlier request or readiness report.
    static string lastCheck;
    static void CheckBackup()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\HomeRecoveryLab\service.ok", true))
        {
            if (key == null) return;
            string check = key.GetValue("Request") as string;
            if (String.IsNullOrEmpty(check) || check == lastCheck) return;
            lastCheck = check;
#if FROZEN_WATCH_TEST
            // Dedicated fault build only. The SCM and ready PID remain live.
            Bench.Note("Watch test frozen at request");
            Thread.Sleep(Timeout.Infinite);
#endif
            bool ok = false;
            try { ok = Compatibility.ValidAttempt() && GuestSetup.BackupReady(); }
            catch (Exception e) { Bench.Note("Watch check error " + e.GetType().Name); }
            key.SetValue("Reply", ok ? check : "!" + check);
            if (!ok) Bench.Note("Watch backup unavailable");
        }
    }

    static void Loop()
    {

        Bench.Note("Watch ready sync=" +
                   Microsoft.Win32.Registry.GetValue(
                       @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System",
                       "RunLogonScriptSync", "-") +
                   " auto=" +
                   Microsoft.Win32.Registry.GetValue(
                       @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon",
                       "AutoAdminLogon", "-"));
        bool verified = false, signedout = false;
#if OWNER_TRIAL
        int occupiedSession = -1;
#endif
        int n = 0;
        while (true)
        {
            try
            {
                if (n == 0)
                {
                    n = Bench.Trial();

                    if (n > 0)
                    {
                        using (
                            var root = RegistryKey.OpenBaseKey(
                                RegistryHive.LocalMachine,
                                RegistryView
                                    .Registry64)) using (var key =
                                                             root.CreateSubKey(
                                                                 @"SOFTWARE\HomeRecoveryLab\service.ok",
                                                                 RegistryKeyPermissionCheck.ReadWriteSubTree,
                                                                 RegistryOptions.Volatile))
                        {
                            if (key == null)
                                throw new IOException("Cannot publish readiness");
                            key.SetValue("Process", Process.GetCurrentProcess().Id, RegistryValueKind.DWord);
                        }
                        Bench.Note("Watch prepared n=" + n);
                    }
                }
                long tick = timer.ElapsedMilliseconds;
                Interlocked.Add(ref active, Math.Min(1000L, tick - previousTick));
                previousTick = tick;
                int id = LabSession.ConsoleId();
                string user = LabSession.ConsoleUser(id);
                int state = LabSession.State(id);
                if (n == 1 && bootRecord == 0)
                    NewHybridBoot(id);
#if OWNER_TRIAL
                if (user == "empty") occupiedSession = -1;
                else if (n == 1 && id > 0 && id != occupiedSession && user != "unknown")
                {
                    // History errors must not skip the lock and logoff checks below.
                    try
                    {
                        if (GuestSetup.Marked("armed"))
                            GuestSetup.CheckRestart(Compatibility.LastBoot(), true);
                    }
                    catch (Exception e) { Bench.Note("Watch occupied history unavailable " + e.GetType().Name); }
                    occupiedSession = id;
                }
#endif
                if (n == 1 && id > 0)
                {
                    CheckRequest(id, user == "empty", ref verified, ref signedout);
                    if (user == "empty") CheckBackup();
                }
                if (n > 0) CheckAbandoned(id, user);
                if (n > 0 && user == "LabSeat" && id > 0 && !verified && !signedout && Scope.Automatic(id))
                {
                    // A settings change can restart the watchdog after the
                    // owner already unlocked a confirmed session.
                    if (Scope.Confirmed(id))
                        verified = true;
                    else if (locked == id && state == 0)
                    {
                        Scope.Confirm(id);
                        verified = true;
                        Bench.Note("Watch lock-confirmed sid=" + id + " state=0");
                    }
                    else
                    {
                        if (logon < 0 && state == 1)
                        {
                            Interlocked.CompareExchange(ref start, active, -1);
                        }
                        long begin = Interlocked.Read(ref start);
                        if (begin >= 0 && active - begin >= 10000 &&
                            LabSession.ConsoleUser(id) == "LabSeat" && LabSession.State(id) != 0 &&
                            Scope.Automatic(id))
                        {
                            signedout = Bench.WTSLogoffSession(IntPtr.Zero, id, false);
                            Bench.Note("Watch logoff=" + signedout + " sid=" + id +
                                       " active_ms=" + (active - begin));
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Bench.Note("Watch error " + e.GetType().Name);
            }
            changed.WaitOne(timer.ElapsedMilliseconds < fastUntil ? 130 : 650);
        }
    }

    static void Main()
    {
        if (Process.GetCurrentProcess().SessionId != 0) return;
#if OWNER_TRIAL
        using (var user = System.Security.Principal.WindowsIdentity.GetCurrent())
            if (!user.IsSystem || Recovery.SafeMode || !GuestSetup.Installed() ||
                !GuestSetup.Marked("installed") || !GuestSetup.Marked("journal")) return;
#else
        if (!String.Equals(Environment.MachineName, "HomeLab", StringComparison.OrdinalIgnoreCase)) return;
#endif
        ServiceBase.Run(new Watch());
    }
}
