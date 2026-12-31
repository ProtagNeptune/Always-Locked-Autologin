// SPDX-License-Identifier: GPL-2.0-or-later
// Test service only. Never packaged in the manager. Use a fresh child of the
// stress fixture for each scenario. The guest cannot supply a command or path.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

static class Exercises
{
    const string Probe = @"C:\Program Files\HomeLabProbes\";
    const string Config = @"SOFTWARE\HomeRecoveryLab";

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool SetSuspendState(byte hibernate, byte force, byte disableWake);

    static void Power(string args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        using (var child = Process.Start(start))
        {
            child.WaitForExit();
            Bench.Note("Exercise power exit=" + child.ExitCode);
        }
    }

    // Restrict failure injection to the two images installed by this fixture.
    static int End(string name)
    {
        int count = 0;
        foreach (var p in Process.GetProcessesByName(name))
        using (p)
        {
            try
            {
                if (!String.Equals(p.MainModule.FileName, Bench.Root + name + ".exe",
                                   StringComparison.OrdinalIgnoreCase)) continue;
                p.Kill();
                ++count;
            }
            catch (InvalidOperationException) {}
        }
        return count;
    }

    static void Interrupt(string code)
    {
        string file = Bench.Root + "trace.log";
        long offset = File.Exists(file) ? new FileInfo(file).Length : 0;
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 90000)
        {
            Thread.Sleep(15);
            if (!File.Exists(file) || new FileInfo(file).Length <= offset) continue;
            string lines;
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(f))
            {
                f.Position = offset;
                lines = reader.ReadToEnd();
            }
            // The provider now writes its submission timestamp at ReportResult.
            if (!lines.Contains("Trial vault_ready=1 ")) continue;
            int sid = LabSession.ConsoleId();
            if (sid <= 0 || !Scope.Automatic(sid)) continue;
            if (code == "late" && LabSession.ConsoleUser(sid) != "LabSeat") continue;
            int state = LabSession.State(sid);
            int helpers = End("Helper"), service = End("Watch");
            Bench.Note("Exercise " + code + " helpers=" + helpers + " service=" + service + " state=" + state);
            return;
        }
        Bench.Note("Exercise missed trigger");
    }

    static void Execute(string code)
    {
        if (code == "combined" || code == "late") { Interrupt(code); return; }
        for (int i = 0; i < 180; ++i)
        {
            Thread.Sleep(1000);
            int sid = LabSession.ConsoleId();
            if (sid <= 0 || !Scope.Confirmed(sid) || LabSession.State(sid) != 0 ||
                LabSession.ConsoleUser(sid) != "LabSeat") continue;
            Thread.Sleep(12000);
            if (LabSession.ConsoleId() != sid || LabSession.State(sid) != 0 ||
                LabSession.ConsoleUser(sid) != "LabSeat") return;
            Bench.Note("Exercise start=" + code + " sid=" + sid + " state=0");
            if (code == "sleep" || code == "hibernate")
            {
                if (code == "hibernate") Power("/h");
                else
                {
                    bool ok = SetSuspendState(0, 0, 0);
                    int error = ok ? 0 : Marshal.GetLastWin32Error();
                    Bench.Note("Exercise sleep=" + ok + " error=" + error);
                }
                Thread.Sleep(5000);
                Bench.Note("Exercise returned sid=" + LabSession.ConsoleId() + " state=" + LabSession.State(sid));
                return;
            }
            // Change the manager's saved comparison data, never Windows.
            if (File.Exists(Probe + "staged")) return;
            using (var key = Registry.LocalMachine.OpenSubKey(Config, true))
            {
                File.WriteAllText(Probe + "staged", code);
                if (code == "unknown") key.DeleteValue("UBR");
                else if (code == "major" || code == "continue") key.SetValue("CurrentBuild", "26200");
                else key.SetValue("UBR", (int)key.GetValue("UBR") - 1);
                int mode = code == "continue" ? 2 : code == "auto" ? 3 :
                           code == "unknown" ? 3 : code == "any" ? 0 : 1;
                key.SetValue("UpdateMode", mode);
                key.Flush();
                Bench.Note("Exercise staged " + code + " mode=" + mode);
            }
            Power("/r /t 2");
            return;
        }
    }

    public static void Run()
    {
        try
        {
            if (!File.Exists(Probe + "stress") || !Recovery.HasLabFirmware() || Recovery.SafeMode ||
                !File.Exists(Bench.Root + "owner") ||
                File.ReadAllText(Bench.Root + "owner") != "HomeLab manager 3" ||
                File.Exists(Probe + "staged")) return;
            foreach (string code in new[] { "combined", "late", "sleep", "hibernate",
                                            "unknown", "major", "revision", "continue", "any", "auto" })
                if (Recovery.HasFirmwareString("HomeLabTest-" + code)) { Execute(code); return; }
        }
        catch (Exception e) { Bench.Note("Exercise error " + e.GetType().Name); }
    }
}
