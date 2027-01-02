// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
using System;
using System.IO;
using System.Diagnostics;
using System.ServiceProcess;
using System.Management;
using System.Threading;
#if LAB_OBSERVE_SIGN_IN
using System.Diagnostics.Eventing.Reader;
#endif

class Gauge : ServiceBase
{
    public Gauge()
    {
        ServiceName = "BenchGauge";
        CanHandleSessionChangeEvent = true;
        AutoLog = false;
    }

    protected override void OnStart(string[] a)
    {
#if LAB_OBSERVE_SIGN_IN
        if (Recovery.HasLabFirmware() && File.Exists(@"C:\Program Files\HomeLabProbes\trace-winlogon"))
            new Thread(TraceWinlogon) { IsBackground = true }.Start();
#endif
        if (File.Exists(@"C:\Program Files\HomeLabProbes\personal") && Recovery.HasLabFirmware())
            new Thread(ObserveApp) { IsBackground = true }.Start();
        new Thread(Exercises.Run) { IsBackground = true }.Start();
        new Thread(ObserveMarker) { IsBackground = true }.Start();
        new Thread(Loop) { IsBackground = true }.Start();
    }

#if LAB_OBSERVE_SIGN_IN
    // Read only after startup. The leading serial timestamp is the time of
    // collection. Never print an event payload, account name or message.
    static void TraceWinlogon()
    {
        try
        {
            for (int pass = 1; pass <= 6; pass++)
            {
                Thread.Sleep(45000);
                int session = LabSession.ConsoleId();
                if (session <= 0) continue;
                int pid = 0;
                DateTime born = DateTime.MaxValue;
                foreach (var process in Process.GetProcessesByName("winlogon"))
                using (process)
                {
                    if (process.SessionId != session) continue;
                    if (pid != 0) throw new InvalidOperationException();
                    pid = process.Id;
                    born = process.StartTime.ToUniversalTime();
                }
                if (pid == 0) continue;
                var query = new EventLogQuery("Microsoft-Windows-Winlogon/Diagnostic", PathType.LogName,
                    "*[System[Provider[@Name='Microsoft-Windows-Winlogon'] and " +
                    "Execution[@ProcessID=" + pid + "] and EventID >= 6105 and EventID <= 6115]]");
                var rows = new System.Collections.Generic.List<string>();
                using (var reader = new EventLogReader(query))
                {
                    while (true)
                    {
                        using (var item = reader.ReadEvent())
                        {
                            if (item == null) break;
                            if (!item.TimeCreated.HasValue || item.ProcessId != pid || rows.Count >= 32)
                                throw new InvalidOperationException();
                            DateTime stamp = item.TimeCreated.Value;
                            if (stamp.ToUniversalTime() < born) continue;
                            rows.Add(item.Id + "@" + stamp.ToLocalTime().ToString("HH:mm:ss.fff",
                                System.Globalization.CultureInfo.InvariantCulture));
                        }
                    }
                }
                if (session != LabSession.ConsoleId()) continue;
                Bench.Note("Winlogon pass=" + pass + " sid=" + session + " count=" + rows.Count +
                           " events=" + String.Join(",", rows));
            }
        }
        catch (Exception e) { Bench.Note("Winlogon unavailable " + e.GetType().Name); }
    }
#endif

    // Live cue for the host only. Replay checks the provider timestamps to
    // reject pauses that missed the handoff or the password result.
    static void ObserveMarker()
    {
        try
        {
            int absent = 0;
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 90000)
            {
                int sid = LabSession.ConsoleId();
                if (sid > 0 && !Scope.Automatic(sid))
                    absent = sid;
                else if (sid > 0 && sid == absent)
                {
                    Bench.Note("Gauge automatic sid=" + sid);
                    return;
                }
                else
                    absent = 0;
                Thread.Sleep(10);
            }
        }
        catch (Exception e) { Bench.Note("Gauge marker error " + e.GetType().Name); }
    }

    // Count launches separately from Electron child processes. Record no
    // command lines, account names, arguments or profile data.
    static void ObserveApp()
    {
        try
        {
            using (var watcher = new ManagementEventWatcher(
                "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='T3 Code (Beta).exe'"))
            {
                watcher.EventArrived += delegate(object sender, EventArrivedEventArgs args) {
                    var item = args.NewEvent;
                    int session = Convert.ToInt32(item["SessionID"]);
                    Bench.Note("App start pid=" + item["ProcessID"] + " parent=" + item["ParentProcessID"] +
                               " sid=" + session + " state=" + LabSession.State(session));
                };
                watcher.Start();
                Bench.Note("App launch monitor ready");
                Thread.Sleep(Timeout.Infinite);
            }
        }
        catch (Exception e) { Bench.Note("App launch monitor error " + e.GetType().Name); }
    }

    static volatile int sid = -1;

    protected override void OnSessionChange(SessionChangeDescription d)
    {
#if LAB_OBSERVE_SIGN_IN
        string entered = Bench.Time();
        int entryConsole = LabSession.ConsoleId();
#endif
        if ((int)d.Reason == 5)
            sid = d.SessionId;
        string user = LabSession.ConsoleUser(d.SessionId);
        string start = Bench.Time();
#if LAB_OBSERVE_SIGN_IN
        int before = LabSession.ConsoleId();
#endif
        int state = LabSession.State(d.SessionId);
#if LAB_OBSERVE_SIGN_IN
        int after = LabSession.ConsoleId();
#endif
        string end = Bench.Time();
        string message = "Gauge WTS=" + (int)d.Reason + " sid=" + d.SessionId + " user=" + user +
                         " state=" + state + ((int)d.Reason == 5 ? " sample=" + start + "/" + end : "");
#if LAB_OBSERVE_SIGN_IN
        // Keep the original report time and its replay limits. Attach the
        // earlier times to the same serial write, even for concurrent callbacks.
        message += "\nCallback reason=" + (int)d.Reason + " sid=" + d.SessionId +
                   " entered=" + entered + " sample=" + start + "/" + end +
                   " console=" + entryConsole + "/" + before + "/" + after;
#endif
        Bench.Note(message);
    }

#if LAB_OBSERVE_SIGN_IN
    // Keep only the named stop code. Neither a reset nor a zero field
    // establishes that Windows recorded a Stop error.
    static string StopCode(EventRecord power)
    {
        try
        {
            var xml = new System.Xml.XmlDocument { XmlResolver = null };
            xml.LoadXml(power.ToXml());
            var ns = new System.Xml.XmlNamespaceManager(xml.NameTable);
            ns.AddNamespace("e", "http://schemas.microsoft.com/win/2004/08/events/event");
            var fields = xml.SelectNodes("/e:Event/e:EventData/e:Data[@Name='BugcheckCode']", ns);
            uint value;
            if (fields.Count == 1 && UInt32.TryParse(fields[0].InnerText,
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value))
                return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception) { }
        return "unknown";
    }
#endif

    static void Arso()
    {
        Thread.Sleep(28000);
#if LAB_OBSERVE_SIGN_IN
        ObserveBootMarker();
#endif
        foreach (int code in new int[] { 27, 41, 6008, 1074 })
        {
            try
            {
                string provider = code == 27     ? "Microsoft-Windows-Kernel-Boot"
                                  : code == 41   ? "Microsoft-Windows-Kernel-Power"
                                  : code == 6008 ? "EventLog"
                                                 : "User32";
                var query = new System.Diagnostics.Eventing.Reader.EventLogQuery(
                    "System", System.Diagnostics.Eventing.Reader.PathType.LogName,
                    "*[System[Provider[@Name='" + provider + "'] and EventID=" + code + "]]");
                query.ReverseDirection = true;
                using (var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(query)) using (
                    var last = reader.ReadEvent())
                {
                    if (last != null)
                    {
                        string extra = code == 27 ? " type=" + last.Properties[0].Value : "";
#if LAB_OBSERVE_SIGN_IN
                        if (code == 41) extra = " stopcode=" + StopCode(last);
#endif
                        Bench.Note("Boot event=" + code + " record=" + last.RecordId +
                                   " when=" + last.TimeCreated.Value.ToString("s") + extra);
#if LAB_OBSERVE_SIGN_IN
                        if (code == 27)
                            ObserveRecurringBoot(last);
#endif
                    }
                    else
                        Bench.Note("Boot event=" + code + " absent");
                }
            }
            catch (Exception e)
            {
                Bench.Note("Boot event=" + code + " " + e.GetType().Name);
            }
        }
        try
        {
            var q = new System.Diagnostics.Eventing.Reader.EventLogQuery(
                "Microsoft-Windows-LSA/Operational", System.Diagnostics.Eventing.Reader.PathType.LogName,
                "*[System[EventID=320]]");
            q.ReverseDirection = true;
            using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
            {
                var ev = r.ReadEvent();
                if (ev != null)
                {
                    Bench.Note("Gauge LSA320 record=" + ev.RecordId +
                               " when=" + ev.TimeCreated.Value.ToString("s"));
                    ev.Dispose();
                }
                else
                    Bench.Note("Gauge LSA320 absent");
            }
        }
        catch (Exception e)
        {
            Bench.Note("Gauge LSA320 " + e.GetType().Name);
        }
    }

    static string Apps(int sid)
    {
        string names = "";
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.SessionId != sid)
                    continue;
                string s = p.ProcessName.ToLowerInvariant();
                switch (s)
                {
                    case "t3 code (beta)":
                    case "t3 code":
                    case "explorer":
                    case "taskmgr":
                    case "entry":
                    case "check":
                    case "helper":
                    case "touch":
                    case "userinit":
                        names += " " + s + "=" + p.Id + "@" + p.StartTime.ToString("HH:mm:ss.fff");
                        break;
                }
            }
            catch
            {
            }
            finally
            {
                p.Dispose();
            }
        }
        return names;
    }

    static int read;
    static readonly DateTime cutoff = DateTime.Now.AddSeconds(-12);

    // Native trace lines contain only a local clock. A comparison of strings
    // can replay the previous boot's sign-in after midnight.
    static bool Recent(string line, DateTime now)
    {
        TimeSpan time;
        if (line.Length < 12 || !TimeSpan.TryParseExact(line.Substring(0, 12), @"hh\:mm\:ss\.fff",
                System.Globalization.CultureInfo.InvariantCulture, out time)) return false;
        DateTime stamp = now.Date + time;
        if (stamp > now) stamp = stamp.AddDays(-1);
        return stamp >= cutoff;
    }

#if LAB_OBSERVE_SIGN_IN
    // Record a recurring approval only if it belongs to this exact Windows boot.
    // A hard reset can roll back event record numbers.
    static void ObserveRecurringBoot(System.Diagnostics.Eventing.Reader.EventRecord boot)
    {
        string result = "unconfirmed";
        try
        {
            using (var lab = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\HomeRecoveryLab"))
            {
                if (lab == null || !Object.Equals(lab.GetValue("SignInMode"), 0)) return;
                var saved = lab.GetValue("RecurringBoot") as string[];
                long id, ticks;
                if (saved != null && saved.Length == 4 && Int64.TryParse(saved[0], out id) &&
                    Int64.TryParse(saved[3], out ticks) && id > 0 && id == boot.RecordId &&
                    boot.TimeCreated.HasValue && ticks == boot.TimeCreated.Value.ToUniversalTime().Ticks)
                    result = (saved[2] == "0" ? "allowed" : "declined") + " boot=" + id + " ticks=" + ticks;
            }
        }
        catch (Exception) { result = "unreadable"; }
        Bench.Note("Gauge recurring=" + result);
    }

    // Sample after startup, outside the provider's decision. Never open the marker for writing.
    static void ObserveBootMarker()
    {
        string result;
        try
        {
            using (var marker = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                       @"SOFTWARE\HomeRecoveryLab\used.once"))
            {
                if (marker == null)
                    result = "absent";
                else
                {
                    result = BootHistory.Describe(marker.GetValue("ObserverHistoryFailure"));
                }
            }
        }
        catch (Exception) { result = "unreadable"; }
        Bench.Note("Gauge boot_marker=" + result);
        if (File.Exists(Bench.Root + "paused"))
            Bench.Note("Gauge paused=1 armed=" + (File.Exists(Bench.Root + "armed") ? "1" : "0"));
    }

    // The guest file can span boots. Keep a few skipped measurements for
    // manual review, never as timestamped events in the live serial stream.
    static void EarlierReadings(string[] lines, int skipped)
    {
        var history = new System.Collections.Generic.List<string>();
        var reading = new System.Text.RegularExpressions.Regex(
            @"^[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3} Observe (session|console_begin|query_begin|state|query_end|console_end)=[0-9]{1,10} pid=[0-9]{1,10}$");
        for (int i = skipped - 1; i >= 0 && history.Count < 21; i--)
            if (reading.IsMatch(lines[i]))
                history.Add("Earlier " + lines[i]);
        if (history.Count == 0)
            return;
        history.Reverse();
        Bench.Note("Gauge observer history\n" + String.Join("\n", history));
    }
#endif

    static void Tail()
    {
        string path = Bench.Root + "trace.log";
        if (!File.Exists(path))
            return;
        try
        {
            string[] lines;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(file))
            {
                string text = reader.ReadToEnd();
                lines = text.Substring(0, text.LastIndexOf('\n') + 1)
                            .Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            }
            int skipped = 0;
            if (read == 0)
            {
                DateTime now = DateTime.Now;
                while (skipped < lines.Length && !Recent(lines[skipped], now))
                    skipped++;
                read = skipped;
            }
            if (lines.Length > read)
            {
                Bench.Note("Trace\n" + String.Join("\n", lines, read, lines.Length - read));
                read = lines.Length;
            }
#if LAB_OBSERVE_SIGN_IN
            if (skipped > 0)
                EarlierReadings(lines, skipped);
#endif
        }
        catch
        {
        }
    }

    static void Loop()
    {
        new Thread(Arso) { IsBackground = true }.Start();
        var timer = Stopwatch.StartNew();
        Bench.Note("Gauge ready");
#if LAB_OBSERVE_SIGN_IN
        Bench.Note("Gauge observer enabled trace=deferred\nCallback timing=2");
        Bench.Note("Gauge input_trace=deferred");
        Bench.Note("Gauge desktop_events=1");
#endif
        string prev = "";
        long beat = 0, due = 0;
        while (true)
        {
            try
            {
                int id = LabSession.ConsoleId();

                if (timer.ElapsedMilliseconds >= due)
                {
                    string prefix = "Gauge n=" + Bench.Trial() + " sid=" + id + " user=" + LabSession.ConsoleUser(id);
                    string start = Bench.Time();
                    int connection;
#if LAB_OBSERVE_SIGN_IN
                    int before = LabSession.ConsoleId();
#endif
                    int state = LabSession.State(id, out connection);
#if LAB_OBSERVE_SIGN_IN
                    int after = LabSession.ConsoleId();
#endif
                    string end = Bench.Time();
                    string line = prefix + " state=" + state + Apps(id);
#if LAB_OBSERVE_SIGN_IN
                    line += " connection=" + connection + " console=" + before + "/" + after;
#endif
                    if (state == 1 || line != prev || timer.ElapsedMilliseconds > beat)
                    {
                        // Process enumeration can delay the log timestamp past input release.
                        Bench.Note(line + (state == 1 ? " sample=" + start + "/" + end : ""));
                        prev = line;
                        beat = timer.ElapsedMilliseconds + 9000;
                    }
                    Tail();
                    due = timer.ElapsedMilliseconds + (timer.ElapsedMilliseconds < 58000 ? 140 : 800);
                }
            }
            catch (Exception e)
            {
                Bench.Note("Gauge error " + e.GetType().Name);
            }
            Thread.Sleep(90);
        }
    }

    static void Main()
    {
        if (!(String.Equals(Environment.MachineName, "HomeLab", StringComparison.OrdinalIgnoreCase) ||
              (String.Equals(Environment.MachineName, "DeskTrial", StringComparison.OrdinalIgnoreCase) &&
               Recovery.HasLabFirmware())) ||
            Process.GetCurrentProcess().SessionId != 0)
            return;
        ServiceBase.Run(new Gauge());
    }
}
