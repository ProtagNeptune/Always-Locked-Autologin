// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics;
using System.IO;

internal static class Notice
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length != 1 || args[0] != "--pause" || !File.Exists(Bench.Root + "installed")) return;
        // Removal can delete TestSid after the sign-in script starts us.
        try { if (!LabSession.IsTarget()) return; }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        DesktopNotice.ShowWhenReady(Process.GetCurrentProcess().SessionId);
    }
}
