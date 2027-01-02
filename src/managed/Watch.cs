// SPDX-License-Identifier: GPL-2.0-or-later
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
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenEventW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetEvent(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
    const uint EventModifyState = 0x0002;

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
#if LAB_OBSERVE_SIGN_IN
            bool readBoot = false;
#endif
            try
            {
                var bootWait = Stopwatch.StartNew();
                Compatibility.RetryBootHistory(
                    () =>
                    {
#if LAB_OBSERVE_SIGN_IN
                        readBoot = false;
#endif
                        long boot = Compatibility.LastBoot();
#if LAB_OBSERVE_SIGN_IN
                        readBoot = true;
#endif
                        GuestSetup.CheckRestart(boot, false);
                    },
                    () =>
                    {
                        int console = LabSession.ConsoleId();
                        if (console <= 0) return false;
                        string user = LabSession.ConsoleUser(console);
                        return user != "empty" && user != "unknown";
                    },
                    () => bootWait.ElapsedMilliseconds,
                    Thread.Sleep);
            }
            catch (Exception e)
            {
                // Refuse this boot, but keep watching for a later Fast Startup.
                bootRefused = true;
                Bench.Note("Watch boot history unavailable " + e.GetType().Name);
                using (var lab = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\HomeRecoveryLab", true))
                using (var marker = lab.CreateSubKey("used.once", RegistryKeyPermissionCheck.ReadWriteSubTree,
                                                     RegistryOptions.Volatile))
                {
#if LAB_OBSERVE_SIGN_IN
                    // Best effort, only after refusal. Never log exception messages or account data.
                    try
                    {
                        int reason = BootHistory.Failure(readBoot, e, () =>
                        {
                            using (var log = new ServiceController("EventLog"))
                                return (int)log.Status;
                        });
                        marker.SetValue("ObserverHistoryFailure", reason, RegistryValueKind.DWord);
                    }
                    catch (Exception) { }
#endif
                }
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
    static volatile int approved = -1, returned = -1;
    static volatile bool bootRefused;
    static SessionRecovery pending;
    static Stopwatch timer = Stopwatch.StartNew();
    static long fastUntil = 49000;
    static readonly AutoResetEvent changed = new AutoResetEvent(false);
    static long active, previousTick;
    static long start = -1;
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

    static void CheckRequest(int id, bool empty, ref bool verified)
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
            checks.Reset();
            SignalAndClearRevoke();
            bootRefused = false;
            approved = returned = locked = logon = -1;
            pending = null;
            Interlocked.Exchange(ref start, -1);
            fastUntil = timer.ElapsedMilliseconds + 49000;
            verified = false;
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
        // Do this before any early return or potentially blocking lookup.
        checks.Invalidate();
        SignalAndClearRevoke();
        changed.Set();
        int sid = d.SessionId;
        int e = (int)d.Reason;
        if (e == 6)
        {
            if (approved == sid) approved = -1;
            if (returned == sid) returned = -1;
            if (locked == sid) locked = -1;
            if (logon == sid) logon = -1;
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
        if (e == 7 && (logon < 0 || logon == sid))
            locked = sid;
        if (e == 8 && (logon == sid || approved == sid))
            returned = sid;
        changed.Set();
        Bench.Note("Watch WTS=" + e + " sid=" + sid + " user=" + LabSession.ConsoleUser(sid) +
                   " state=" + LabSession.State(sid));
    }

    // Reply from the watchdog loop itself. A separate responder would mask a
    // blocked watchdog. Never reuse an earlier request or readiness report.
    static readonly ConsoleChecks checks = new ConsoleChecks();
    static string lastCheck;
    // Guard only non-blocking handle swaps and SetEvent calls so OnSessionChange
    // can revoke an in-flight approval immediately without blocking the SCM.
    static readonly object revokeLock = new object();
    static IntPtr activeRevokeHandle = IntPtr.Zero;

    static void SignalAndClearRevoke()
    {
        lock (revokeLock)
        {
            if (activeRevokeHandle != IntPtr.Zero)
            {
                SetEvent(activeRevokeHandle);
                CloseHandle(activeRevokeHandle);
                activeRevokeHandle = IntPtr.Zero;
            }
        }
    }

    static void ReleaseRevokeWithoutSignal()
    {
        lock (revokeLock)
        {
            if (activeRevokeHandle != IntPtr.Zero)
            {
                CloseHandle(activeRevokeHandle);
                activeRevokeHandle = IntPtr.Zero;
            }
        }
    }

    static bool BindRevokeEvent(string check, long revision)
    {
        string name = @"Global\HomeRecoveryLab.WatchRevoke." + check.Substring(1);
        IntPtr handle = OpenEventW(EventModifyState, false, name);
        if (handle == IntPtr.Zero)
            return false;
        lock (revokeLock)
        {
            if (activeRevokeHandle != IntPtr.Zero)
                CloseHandle(activeRevokeHandle);
            if (revision != checks.Revision)
            {
                SetEvent(handle);
                CloseHandle(handle);
                activeRevokeHandle = IntPtr.Zero;
                return false;
            }
            activeRevokeHandle = handle;
            return true;
        }
    }
#if OWNER_TRIAL
    static readonly LockPolicyWatch policyWatch = new LockPolicyWatch();

    static bool PolicyConflict()
    {
        return policyWatch.Conflict(() => LockPolicy.CheckLoadedProfile(GuestSetup.AccountSid()));
    }

    static void CheckForPolicyChange(string user)
    {
        // A trial may already have consumed its marker. Never re-create it.
        // Save the pause after responding to the provider and handling any
        // current session. A write failure must not stop those protections.
        if (!policyWatch.Blocked && user != "LabSeat") return;
        if (GuestSetup.Marked("armed") && PolicyConflict())
        {
            checks.Invalidate();
            SignalAndClearRevoke();
            File.Move(Bench.Root + "armed", Bench.Root + "paused");
            Bench.Note("Watch paused for account lock policy");
        }
    }
#endif

    static void CheckBackup(int console, long revision)
    {
        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\HomeRecoveryLab\service.ok", true))
        {
            if (key == null) return;
            string check = key.GetValue("Request") as string;
            if (String.IsNullOrEmpty(check) || check == lastCheck) return;
            lastCheck = check;
            string reply = key.GetValue("Reply") as string;
            if (reply == check || reply == "!" + check ||
                (reply != null && reply.StartsWith(check + ":", StringComparison.Ordinal))) return;
#if FROZEN_WATCH_TEST
            // Dedicated fault build only. The SCM and ready PID remain live.
            Bench.Note("Watch test frozen at request");
            Thread.Sleep(Timeout.Infinite);
#endif
            // The console sampled in Loop can change while checking the
            // installation. Read it again before answering this challenge.
            string answer = "!" + check;
            try
            {
                if (!bootRefused && Compatibility.ValidAttempt() && GuestSetup.BackupReady() && !Scope.Automatic(console)
#if OWNER_TRIAL
                    && !PolicyConflict()
#endif
                    )
                {
                    string role = LabSession.ConsoleUser(console);
                    int connection;
                    int flags = LabSession.State(console, out connection, requireVacant: true);
                    answer = checks.Reply(revision, check, console, role, connection, flags,
                                          LabSession.ConsoleId(), timer.ElapsedMilliseconds);
                }
            }
            catch (Exception e) { Bench.Note("Watch check error " + e.GetType().Name); }
            bool ok = answer[0] != '!';
            if (ok)
            {
                if (check[0] == 'B')
                {
                    if (!BindRevokeEvent(check, revision))
                    {
                        ok = false;
                        answer = "!" + check;
                    }
                }
                else
                {
                    ReleaseRevokeWithoutSignal();
                    if (revision != checks.Revision)
                    {
                        ok = false;
                        answer = "!" + check;
                    }
                }
            }
            if (ok) approved = console;
            else
            {
                checks.Invalidate();
                SignalAndClearRevoke();
            }
            key.SetValue("Reply", answer);
            if (!ok) Bench.Note("Watch backup unavailable");
        }
    }

    static bool StillExposed(int sid)
    {
        if (sid != logon && sid != approved) return false;
        if (LabSession.ConsoleUser(sid) != "LabSeat" || !Scope.Automatic(sid) ||
            Scope.Confirmed(sid)) return false;
        int connection;
        int flags = LabSession.State(sid, out connection);
        return pending.Observe(LabSession.ConsoleId(), connection, flags) &&
               sid != returned && (sid == logon || sid == approved);
    }

    static void ProtectSession(int console, ref bool verified)
    {
        // A disconnect normally assigns the console a different session.
        // Keep watching the original session, including while there is no console.
        int sid = pending != null ? pending.Session : logon;
        // A restarted service has neither the original logon event nor
        // this boot's readiness exchange. Never adopt an occupied desktop.
        if (sid <= 0) sid = approved;
        if (sid != logon && sid != approved) return;
        if (sid <= 0 || !Scope.Automatic(sid) || LabSession.ConsoleUser(sid) != "LabSeat")
            return;

        // A settings change can restart the watchdog after a manual unlock.
        if (Scope.Confirmed(sid))
        {
            verified = true;
            return;
        }
        if (returned == sid)
        {
            // Windows reported an unlock between polls. The session has
            // already passed through a lock, even if we missed that sample.
            Scope.Confirm(sid);
            verified = true;
            Bench.Note("Watch unlock observed sid=" + sid);
            return;
        }

        int connection;
        int flags = LabSession.State(sid, out connection);
        if (pending == null)
        {
            if (logon != sid && flags != 1 && locked != sid &&
                connection != LabSession.Disconnected) return;
            long begin = Interlocked.Read(ref start);
            if (logon != sid || begin < 0) begin = active;
            pending = new SessionRecovery(sid, begin);
        }

        switch (pending.Next(active, console, connection, flags, locked == sid))
        {
            case SessionRecovery.Action.Confirm:
                Scope.Confirm(sid);
                verified = true;
                Bench.Note("Watch lock-confirmed sid=" + sid + " state=0 connection=" + connection);
                break;
            case SessionRecovery.Action.Disconnect:
                int sequence = (Scope.DisconnectSequence(sid) & ~1) + 2;
                if (!StillExposed(sid)) return;
                Scope.Set(sid, "WatchDisconnect", sequence - 1);
                if (!StillExposed(sid)) return;
                bool sent = Bench.WTSDisconnectSession(IntPtr.Zero, sid, false);
                int error = sent ? 0 : Marshal.GetLastWin32Error();
                // Do not credit time spent inside the call to the grace period.
                previousTick = timer.ElapsedMilliseconds;
                pending.Requested(active);
                Scope.Set(sid, "WatchDisconnect", sequence);
                Bench.Note("Watch disconnect=" + sent + " sid=" + sid + " error=" + error);
                break;
            case SessionRecovery.Action.SignOut:
                if (!StillExposed(sid)) return;
                // Acceptance is asynchronous. Keep monitoring until Windows
                // ends the session or reports protection. Rate-limit retries.
                bool sentLogoff = Bench.WTSLogoffSession(IntPtr.Zero, sid, false);
                previousTick = timer.ElapsedMilliseconds;
                pending.Requested(active);
                Bench.Note("Watch logoff=" + sentLogoff + " sid=" + sid);
                break;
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
        bool verified = false;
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
                long revision = checks.Revision;
                int id = LabSession.ConsoleId();
                string user = LabSession.ConsoleUser(id);
                if (checks.Pending(tick))
                {
                    int connection;
                    int flags = LabSession.State(id, out connection, requireVacant: true);
                    checks.Observe(id, user, connection, flags, LabSession.ConsoleId());
                }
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
                    CheckRequest(id, user == "empty", ref verified);
                    if (user == "empty") CheckBackup(id, revision);
                }
                if (n > 0 && !verified)
                    ProtectSession(id, ref verified);
#if OWNER_TRIAL
                if (n == 1) CheckForPolicyChange(user);
#endif
            }
            catch (Exception e)
            {
                checks.Invalidate();
                SignalAndClearRevoke();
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
