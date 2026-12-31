// SPDX-License-Identifier: GPL-2.0-or-later
// Compile with SessionRecovery.cs, state.cs and common.cs. No OS calls.
using System;
using Step = SessionRecovery.Action;

internal static class SessionRecoveryTests
{
    static int checks;

    static void Check(Step expected, Step actual)
    {
        checks++;
        if (expected != actual)
            throw new Exception("Check " + checks + " expected " + expected + ", got " + actual);
    }

    // The routine poll selected sign-out, but the final reading changed.
    // On return the watchdog must wait and try disconnecting again first.
    static void CheckFinalReading(int console, int connection, int flags)
    {
        var guard = new SessionRecovery(1, 0);
        guard.Requested(10000);
        Check(Step.SignOut, guard.Next(13000, 1, LabSession.Active, 1, false));
        if (guard.Observe(console, connection, flags))
            throw new Exception("Final check did not stop sign-out");
        Check(Step.Wait, guard.Next(13100, 1, LabSession.Active, 1, false));
        Check(Step.Wait, guard.Next(23099, 1, LabSession.Active, 1, false));
        Check(Step.Disconnect, guard.Next(23100, 1, LabSession.Active, 1, false));
    }

    static void Main()
    {
        var guard = new SessionRecovery(1, 200);
        Check(Step.Wait, guard.Next(10199, 1, LabSession.Active, 1, false));
        Check(Step.Wait, guard.Next(10200, 1, LabSession.Active, 0, false));
        Check(Step.Confirm, guard.Next(10200, 1, LabSession.Active, 0, true));

        guard = new SessionRecovery(1, 200);
        Check(Step.Wait, guard.Next(10200, 1, -1, -1, false));
        Check(Step.Wait, guard.Next(10200, 1, LabSession.Active, -1, false));
        Check(Step.Disconnect, guard.Next(11000, 1, LabSession.Active, 1, false));
        guard.Requested(11000);
        Check(Step.Wait, guard.Next(13999, 1, LabSession.Active, 1, false));
        Check(Step.Wait, guard.Next(14000, -1, LabSession.Active, 1, false));
        Check(Step.Wait, guard.Next(14000, 1, LabSession.Active, -2, false));
        Check(Step.SignOut, guard.Next(14000, 1, LabSession.Active, 1, false));
        guard.Requested(14000);
        Check(Step.Wait, guard.Next(16999, 1, LabSession.Active, 1, false));
        Check(Step.SignOut, guard.Next(17000, 1, LabSession.Active, 1, false));

        // A console move alone invalidates the old sign-out deadline.
        guard = new SessionRecovery(1, 0);
        guard.Requested(10000);
        Check(Step.Wait, guard.Next(13000, 2, LabSession.Active, 1, false));
        Check(Step.Wait, guard.Next(13100, 1, LabSession.Active, 1, false));

        CheckFinalReading(2, LabSession.Active, 1);
        CheckFinalReading(1, LabSession.Disconnected, 1);
        CheckFinalReading(1, LabSession.Active, 0);

        // The original session can remain unlocked after the console moves.
        guard = new SessionRecovery(1, 0);
        guard.Requested(10000);
        Check(Step.Wait, guard.Next(10100, -1, LabSession.Disconnected, 1, false));
        Check(Step.Wait, guard.Next(17500, 2, LabSession.Disconnected, 1, true));
        Check(Step.Confirm, guard.Next(17600, 2, LabSession.Disconnected, 0, false));

        guard = new SessionRecovery(1, 0);
        guard.Requested(10000);
        Check(Step.Wait, guard.Next(14000, 1, LabSession.Disconnected, 1, false));
        Check(Step.Wait, guard.Next(15000, 1, LabSession.Active, 1, false));
        Check(Step.Wait, guard.Next(24999, 1, LabSession.Active, 1, false));
        Check(Step.Disconnect, guard.Next(25000, 1, LabSession.Active, 1, false));
        Console.WriteLine(checks + " recovery decisions passed");
    }
}
