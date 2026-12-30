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

    static void Check(int expected, string saved = Saved, string current = "empty",
                      string first = "300/490/105", string anchor = "300/510/125",
                      string latest = "empty")
    {
        int decision = RestartSignOn.CompareRecurring(saved, current, (query, reverse) =>
        {
            if (!reverse && query == "*") return first;
            if (reverse && query == "*[System[EventRecordID=510]]") return anchor;
            if (reverse && query == "*[System[EventID=320 or EventID=322]]") return latest;
            throw new Exception("Unexpected query " + query);
        });
        if (decision != expected) throw new Exception("Decision " + decision + ", expected " + expected);
    }

    static void Main()
    {
        Check(0);
        Check(0, current: "320/484/100|300/540/173");
        Check(0, saved: "322/484/100|300/510/125");
        Check(-1, saved: "320/484/100"); // Old format without a second record.
        Check(-1, saved: "320/484/100|300/483/99");
        Check(-1, first: "300/1/200");
        Check(-1, first: "empty");
        Check(-1, anchor: "empty");
        Check(-1, anchor: "300/510/205"); // Reused record ID.
        Check(320, current: "320/550/190|300/560/220");
        Check(322, current: "322/550/190");
        Check(320, latest: "320/550/190"); // Preparation during the check.
        Check(322, latest: "322/550/190");
        Console.WriteLine("Restart history checks passed.");
    }
}
