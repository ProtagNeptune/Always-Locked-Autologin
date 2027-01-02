// SPDX-License-Identifier: GPL-2.0-or-later
// Compile with SessionRecovery.cs, state.cs and common.cs. No OS calls.
using System;
using System.Runtime.InteropServices;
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

    static void Expect(string expected, string actual)
    {
        checks++;
        if (expected != actual) throw new Exception("Console check " + checks + " failed");
    }

    const string Id = "{00000000-0000-0000-0000-000000000001}";
    const string First = "A" + Id, Second = "B" + Id;

    static string Read(ConsoleChecks pair, string request, int session = 12)
    {
        return pair.Reply(pair.Revision, request, session, "empty", 1, 0, session, 100);
    }

    static ConsoleChecks Started()
    {
        var pair = new ConsoleChecks();
        Expect(First + ":P:12", Read(pair, First));
        return pair;
    }

    static void CheckPair()
    {
        var pair = Started();
        pair.Observe(12, "empty", 1, 0, 12);
        Expect(Second + ":P:12", Read(pair, Second));
        Expect("!" + Second, Read(pair, Second));
        Expect("!" + Second, Read(new ConsoleChecks(), Second));
        Expect("!" + Second, Read(Started(), Second, 13));
        const string otherId = "{00000000-0000-0000-0000-000000000002}";
        string other = "B" + otherId;
        pair = Started();
        Expect("!" + other, Read(pair, other));
        Expect("!" + Second, Read(pair, Second));
        pair = Started();
        Expect("A" + otherId + ":P:12", Read(pair, "A" + otherId));
        Expect("!" + Second, Read(pair, Second));
        pair = Started();
        pair.Reset();
        Expect("!" + Second, Read(pair, Second));
        Expect(First + ":P:12", Read(pair, First));
        foreach (string bad in new[] { Id, "C" + Id, "A", First + "0", "A" + Guid.Empty.ToString("B") })
            Expect("!" + bad, Read(new ConsoleChecks(), bad));

        // A notification can arrive in either query or between the two.
        foreach (string request in new[] { First, Second })
        {
            pair = request == First ? new ConsoleChecks() : Started();
            long before = pair.Revision;
            pair.Invalidate();
            Expect("!" + request, pair.Reply(before, request, 12, "empty", 1, 0, 12, 100));
            Expect("!" + Second, Read(pair, Second));
        }
        pair = Started();
        pair.Invalidate();
        Expect("!" + Second, Read(pair, Second));
        Expect(First + ":P:12", Read(pair, First));
        Expect(Second + ":P:12", Read(pair, Second));

        foreach (int id in new[] { 0, -1, 13 })
        {
            pair = Started();
            pair.Observe(id, "empty", 1, 0, id);
            pair.Observe(12, "empty", 1, 0, 12);
            Expect("!" + Second, Read(pair, Second));
        }
        foreach (string user in new[] { "other", "unknown", "LabSeat", null })
        {
            pair = Started();
            pair.Observe(12, user, 1, 0, 12);
            Expect("!" + Second, Read(pair, Second));
        }
    }

    static void CheckInterveningPoll(int connection, int flags, int console = 12)
    {
        var pair = Started();
        pair.Observe(12, "empty", connection, flags, console);
        // A later good poll and a good second request cannot erase the refusal.
        pair.Observe(12, "empty", 1, 0, 12);
        Expect("!" + Second, Read(pair, Second));
        Expect(First + ":P:12", Read(pair, First));
        Expect(Second + ":P:12", Read(pair, Second));
    }

    static void CheckPending()
    {
        foreach (int flags in new[] { -2, -1, 1, 2 })
            CheckInterveningPoll(LabSession.Connected, flags);
        foreach (int state in new[] { -1, LabSession.Active, LabSession.Disconnected, 2 })
            CheckInterveningPoll(state, 0);
        CheckInterveningPoll(LabSession.Connected, 0, 13);
        CheckInterveningPoll(LabSession.Connected, 0, -1);

        var pair = Started();
        Expect("True", pair.Pending(15099).ToString());
        Expect(Second + ":P:12", pair.Reply(0, Second, 12, "empty", 1, 0, 12, 15099));
        Expect("False", pair.Pending(15099).ToString());
        foreach (long time in new long[] { 99, 15100, 30000 })
        {
            pair = Started();
            Expect("False", pair.Pending(time).ToString());
            Expect("!" + Second, Read(pair, Second));
            // The second reply can cross the deadline after the last poll.
            Expect("!" + Second, Started().Reply(0, Second, 12, "empty", 1, 0, 12, time));
        }
        pair = Started();
        pair.Invalidate();
        Expect("False", pair.Pending(101).ToString());
    }

    static void CheckConsole()
    {
        // A successful query with missing or malformed data is inconclusive.
        Expect(null, LabSession.ReadName(IntPtr.Zero, 2));
        IntPtr data = Marshal.StringToHGlobalUni("x\0y");
        try
        {
            Expect(null, LabSession.ReadName(data, 0));
            Expect(null, LabSession.ReadName(data, 1));
            Expect(null, LabSession.ReadName(data, 2));
            Expect(null, LabSession.ReadName(data, 3));
            Expect("x", LabSession.ReadName(data, 4));
            Expect(null, LabSession.ReadName(data, 8));
            Expect("", LabSession.ReadName(IntPtr.Add(data, 2), 2));
        }
        finally { Marshal.FreeHGlobal(data); }

        var pair = new ConsoleChecks();
        Expect(First + ":P:12", Read(pair, First));
        Expect(First + ":P:1", Read(pair, First, 1));
        Expect("!" + First, pair.Reply(0, First, 12, "empty", 1, 0, 2, 100));
        Expect("!" + First, pair.Reply(0, First, 12, "empty", 1, 0, -1, 100));
        Expect("!" + First, Read(pair, First, 0));
        Expect("!" + First, Read(pair, First, -1));
        foreach (string role in new[] { "LabSeat", "other", "unknown", "", null })
            Expect("!" + First, pair.Reply(0, First, 12, role, 1, 0, 12, 100));
        foreach (int state in new[] { -1, 0, 2, 3, 4, 5, 6, 7, 8, 9, 10 })
            Expect("!" + First, pair.Reply(0, First, 12, "empty", state, 0, 12, 100));
        foreach (int flags in new[] { -2, -1, 1, 2, 9 })
            Expect("!" + First, pair.Reply(0, First, 12, "empty", 1, flags, 12, 100));

        data = Marshal.AllocHGlobal(20);
        try
        {
            int connection;
            Expect("-2", LabSession.ReadState(IntPtr.Zero, 20, 12, out connection).ToString());
            Marshal.Copy(new int[] { 1, 0, 12, 1, 0 }, 0, data, 5);
            Expect("-2", LabSession.ReadState(data, 19, 12, out connection).ToString());
            Expect("-2", LabSession.ReadState(data, 20, 11, out connection).ToString());
            Expect("-1", connection.ToString());
            int result = LabSession.ReadState(data, 20, 12, out connection);
            Expect(First + ":P:12", pair.Reply(0, First, 12, "empty", connection, result, 12, 100));
            Marshal.WriteInt32(data, 16, 1);
            result = LabSession.ReadState(data, 20, 12, out connection);
            Expect("!" + Second, pair.Reply(0, Second, 12, "empty", connection, result, 12, 100));
            Expect("!" + Second, Read(pair, Second));
            Marshal.WriteInt32(data, 0, 2);
            Expect("-2", LabSession.ReadState(data, 20, 12, out connection).ToString());
            Expect("-1", connection.ToString());
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    static void CheckVacantSnapshot()
    {
        // WTSINFOEXW level 1 through the end of the UserName array.
        IntPtr data = Marshal.AllocHGlobal(128);
        try
        {
            Marshal.Copy(new byte[128], 0, data, 128);
            Marshal.Copy(new int[] { 1, 0, 12, 1, 0 }, 0, data, 5);
            int connection;
            int flags = LabSession.ReadState(data, 128, 12, out connection, requireVacant: true);
            var pair = new ConsoleChecks();
            Expect(First + ":P:12", pair.Reply(0, First, 12, "empty", connection, flags, 12, 100));
            Expect(Second + ":P:12", pair.Reply(0, Second, 12, "empty", connection, flags, 12, 101));
            // A short record cannot approve even if the first WCHAR is zero.
            Expect("-2", LabSession.ReadState(data, 127, 12, out connection, true).ToString());
            Expect("-1", connection.ToString());
            // Nonempty UTF-16 name whose low byte alone looks empty.
            Marshal.WriteInt16(data, 86, 0x100);
            flags = LabSession.ReadState(data, 128, 12, out connection, requireVacant: true);
            Expect("-2", flags.ToString());
            Expect("-1", connection.ToString());
            Expect("!" + First, pair.Reply(0, First, 12, "empty", connection, flags, 12, 200));
            pair = Started();
            Expect("!" + Second, pair.Reply(0, Second, 12, "empty", connection, flags, 12, 201));
            pair = Started();
            pair.Observe(12, "empty", connection, flags, 12);
            Expect("!" + Second, Read(pair, Second));
            Expect("0", LabSession.ReadState(data, 128, 12, out connection).ToString());
            Expect("1", connection.ToString());
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    static void Main()
    {
        CheckConsole();
        CheckVacantSnapshot();
        CheckPair();
        CheckPending();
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
        Console.WriteLine(checks + " console and recovery checks passed");
    }
}
