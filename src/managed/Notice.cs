using System;
using System.Diagnostics;

internal static class Notice
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length != 1 || args[0] != "--pause" || !LabSession.IsTarget()) return;
        DesktopNotice.ShowWhenReady(Process.GetCurrentProcess().SessionId);
    }
}
