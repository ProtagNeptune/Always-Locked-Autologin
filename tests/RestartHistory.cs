// SPDX-License-Identifier: GPL-2.0-or-later
// Compile with src/managed/RestartSignOn.cs. No access to live logs or settings.
using System;

internal static class Compatibility
{
    internal static long LastBoot() { throw new NotSupportedException(); }
    internal static long BootTime(long boot) { throw new NotSupportedException(); }
}

internal static class RestartHistory
{
    const string Saved = "320/484/100|300/510/125";

    static Func<string, bool, string> Log(string first = "300/490/105", string latest = "300/510/125")
    {
        return (query, reverse) =>
        {
            if (!reverse && query == "*") return first;
            if (reverse && query == "*[System[EventRecordID=510 or EventID=320 or EventID=322]]") return latest;
            throw new Exception("Unexpected query " + query);
        };
    }

    static void Check(int expected, string saved = Saved, string current = "empty",
                      string first = "300/490/105", string latest = "300/510/125")
    {
        int decision = RestartSignOn.CompareRecurring(saved, current, Log(first, latest));
        if (decision != expected) throw new Exception("Decision " + decision + ", expected " + expected);
    }

    static void Main()
    {
        string proof;
        if (RestartSignOn.DecideBoot(Saved, "empty", Log(), out proof) != 0)
            throw new Exception("Expected rollover approval");
        Check(-1, proof, latest: "empty"); // Lost before opening the vault.
        Check(0, proof);
        Check(-1, proof, latest: "300/510/205"); // Reused ID before submission.
        Check(-1, proof, current: "320/484/100"); // Old preparation reappeared.
        Check(320, proof, latest: "320/550/190"); // Preparation during the check.
        string next;
        if (RestartSignOn.DecideBoot(proof, "empty", Log(), out next) != 0 || next != "empty")
            throw new Exception("Expected a new boot to use the empty baseline");
        Check(0, current: "320/484/100");
        Check(0, current: "320/484/100|300/540/173");
        Check(0, saved: "322/484/100|300/510/125");
        Check(-1, saved: "320/484/100"); // Old format without a second record.
        Check(-1, saved: "320/484/100|300/483/99");
        Check(-1, first: "300/1/200");
        Check(-1, first: "300/484/100");
        Check(-1, latest: "empty");
        Check(320, current: "320/550/190|300/560/220");
        Check(322, current: "322/550/190");
        Check(322, latest: "322/550/190");
        Console.WriteLine("Restart history checks passed.");
    }
}
