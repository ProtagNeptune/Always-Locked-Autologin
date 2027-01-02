// SPDX-License-Identifier: GPL-2.0-or-later
// Compile with src/managed/LockPolicy.cs. No access to the machine's registry.
using System;

internal static class LockPolicyTests
{
    static int checks;

    static void Expect(bool condition)
    {
        checks++;
        if (!condition) throw new Exception("Unexpected policy watch result in check " + checks);
    }

    static void Check(int status, uint bytes, uint value, bool allowed)
    {
        checks++;
        bool accepted = false;
        try { LockPolicy.Validate(status, bytes, value); accepted = true; }
        catch (InvalidOperationException) {}
        if (accepted != allowed)
            throw new Exception("Unexpected lock policy result in check " + checks);
    }

    static void Main()
    {
        Check(2, 0, 0, true);    // Absent
        Check(0, 4, 0, true);    // Explicitly off
        Check(0, 4, 1, false);   // Remove Lock Computer
        Check(0, 4, 2, false);
        Check(0, 4, UInt32.MaxValue, false);
        Check(0, 0, 0, false);
        Check(0, 2, 0, false);
        Check(0, 8, 0, false);
        Check(5, 4, 0, false);   // Access denied
        Check(234, 8, 0, false); // More data
        Check(1630, 4, 0, false); // Unsupported type
        Expect(LockPolicy.ProfileLoaded(0));
        Expect(!LockPolicy.ProfileLoaded(2));
        foreach (int failure in new[] { 5, 1018 })
        {
            var watch = new LockPolicyWatch();
            Expect(watch.Conflict(() => LockPolicy.ProfileLoaded(failure)));
        }
        foreach (int status in new[] { 0, 1630 })
        {
            var watch = new LockPolicyWatch();
            Expect(!watch.Conflict(() => LockPolicy.ProfileLoaded(2)));
            Expect(!watch.Conflict(() => { LockPolicy.Validate(0, 4, 0); return true; }));
            Expect(watch.Conflict(() => { LockPolicy.Validate(status, 4, 1); return true; }));
            Expect(watch.Blocked);
            Expect(watch.Conflict(() => false)); // Profile unloaded
            Expect(watch.Conflict(() => true));  // Restriction removed
        }
        Console.WriteLine(checks + " lock policy checks passed");
    }
}
