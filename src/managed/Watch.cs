using Microsoft.Win32;
using System;
using System.IO;
using System.Diagnostics;
using System.ServiceProcess;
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
        new Thread(Loop) { IsBackground = true }.Start();
    }

    static volatile int locked = -1, logon = -1;
    static Stopwatch timer = Stopwatch.StartNew();
    static long start = -1;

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
            Interlocked.Exchange(ref start, timer.ElapsedMilliseconds);
        }
        if (e == 7)
            locked = sid;
        Bench.Note("Watch WTS=" + e + " sid=" + sid + " user=" + LabSession.ConsoleUser(sid) +
                   " state=" + LabSession.State(sid));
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
                        }
                        Bench.Note("Watch prepared n=" + n);
                    }
                }
                int id = LabSession.ConsoleId();
                string user = LabSession.ConsoleUser(id);
                int state = LabSession.State(id);
                if (n > 0 && user == "LabSeat" && id > 0 && !verified && !signedout && Scope.Automatic(id))
                {
                    if (locked == id && state == 0)
                    {
                        Scope.Confirm(id);
                        verified = true;
                        Bench.Note("Watch lock-confirmed sid=" + id + " state=0");
                    }
                    else
                    {
                        if (logon < 0 && state == 1)
                        {
                            Interlocked.CompareExchange(ref start, timer.ElapsedMilliseconds, -1);
                        }
                        long begin = Interlocked.Read(ref start);
                        if (begin >= 0 && timer.ElapsedMilliseconds - begin >= 10000 &&
                            LabSession.ConsoleUser(id) == "LabSeat" && LabSession.State(id) != 0 &&
                            Scope.Automatic(id))
                        {
                            signedout = Bench.WTSLogoffSession(IntPtr.Zero, id, false);
                            Bench.Note("Watch logoff=" + signedout + " sid=" + id +
                                       " after_ms=" + (timer.ElapsedMilliseconds - begin));
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Bench.Note("Watch error " + e.GetType().Name);
            }
            Thread.Sleep(timer.ElapsedMilliseconds < 49000 ? 130 : 650);
        }
    }

    static void Main()
    {
        if (!String.Equals(Environment.MachineName, "HomeLab", StringComparison.OrdinalIgnoreCase) ||
            Process.GetCurrentProcess().SessionId != 0)
            return;
        ServiceBase.Run(new Watch());
    }
}
