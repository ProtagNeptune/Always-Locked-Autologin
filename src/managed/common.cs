using System;
using System.IO;
using System.IO.Ports;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using System.ServiceProcess;

static class Bench
{
    public const string Root = @"C:\Program Files\ArsoLab\";

    public static int Trial()
    {
        for (int n = 1; n <= 8; n++)
            if (File.Exists(Root + "case." + n))
                return n;
        return 0;
    }

    static readonly object gate = new object();

    public static string Time()
    {
        return DateTime.Now.ToString("HH:mm:ss.fff");
    }

    public static void Note(string s)
    {
        string line = Time() + " " + s;
        lock (gate)
        {
            for (int n = 0; n < 10; n++)
            {
                try
                {
                    using (var p = new SerialPort("COM1", 9600))
                    {
                        p.WriteTimeout = 1000;
                        p.Open();
                        p.WriteLine(line);
                        return;
                    }
                }
                catch
                {
                    // Booting without the lab serial device is supported.
                    if (n == 0)
                    {
                        try { if (Array.IndexOf(SerialPort.GetPortNames(), "COM1") < 0) return; }
                        catch { return; }
                    }
                    Thread.Sleep(30);
                }
            }
        }
    }

    [DllImport("wtsapi32.dll")]
    public static extern bool WTSLogoffSession(IntPtr server, int session, bool wait);
}
