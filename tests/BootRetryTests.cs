// SPDX-License-Identifier: GPL-2.0-or-later
// Compile with src/managed/Compatibility.cs. Uses synthetic exceptions and clocks only.
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Runtime.Serialization;

internal static class BootRetryTests
{
    static int checks;

    sealed class SampleError : EventLogException
    {
        readonly object code;
        internal SampleError(object number) : base("private") { code = number; }

        public override void GetObjectData(SerializationInfo info, StreamingContext context)
        {
            if (code == null) throw new InvalidOperationException("private");
            info.AddValue("Message", "private");
            info.AddValue("errorCode", code);
        }
    }

    static void Require(bool condition, string message)
    {
        checks++;
        if (!condition) throw new Exception("Check " + checks + " failed: " + message);
    }

    static void ExpectThrows<T>(Action action, string message) where T : Exception
    {
        checks++;
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("Check " + checks + " failed: expected " + typeof(T).Name + " (" + message + ")");
    }

    static void Main()
    {
        // Error classification
        Require(Compatibility.IsTransientEventLogError(new SampleError(1722)), "1722 must be transient");
        Require(Compatibility.IsTransientEventLogError(new SampleError(1753)), "1753 must be transient");
        Require(!Compatibility.IsTransientEventLogError(new SampleError(5)), "5 must not be transient");
        Require(!Compatibility.IsTransientEventLogError(new SampleError(15007)), "15007 must not be transient");
        Require(!Compatibility.IsTransientEventLogError(new SampleError(0)), "0 must not be transient");
        Require(!Compatibility.IsTransientEventLogError(new SampleError(-1)), "-1 must not be transient");
        Require(!Compatibility.IsTransientEventLogError(new SampleError(65536)), "65536 must not be transient");
        Require(!Compatibility.IsTransientEventLogError(new SampleError("1722")), "string must not be transient");
        Require(!Compatibility.IsTransientEventLogError(new SampleError(null)), "throwing serialization must not be transient");
        Require(!Compatibility.IsTransientEventLogError(new UnauthorizedAccessException()), "access denied must not be transient");
        Require(!Compatibility.IsTransientEventLogError(new InvalidDataException()), "invalid data must not be transient");
        Require(!Compatibility.IsTransientEventLogError(null), "null must not be transient");

        // Immediate success: zero sleeps
        int calls = 0;
        var sleeps = new List<int>();
        long now = 100;
        Compatibility.RetryBootHistory(() => { calls++; }, () => false, () => now, ms => { sleeps.Add(ms); now += ms; });
        Require(calls == 1 && sleeps.Count == 0, "immediate success should not sleep");

        // Transient 1722 then 1753 then success
        calls = 0;
        sleeps.Clear();
        now = 0;
        Compatibility.RetryBootHistory(
            () =>
            {
                calls++;
                if (calls == 1) throw new SampleError(1722);
                if (calls == 2) throw new SampleError(1753);
            },
            () => false,
            () => now,
            ms => { sleeps.Add(ms); now += ms; },
            timeoutMs: 5000, intervalMs: 200);
        Require(calls == 3 && sleeps.Count == 2 && sleeps[0] == 200 && sleeps[1] == 200, "should retry transient errors until success");

        // Non-transient error stops immediately with zero sleeps
        calls = 0;
        sleeps.Clear();
        now = 0;
        ExpectThrows<EventLogException>(() =>
            Compatibility.RetryBootHistory(
                () => { calls++; throw new SampleError(5); },
                () => false, () => now, ms => { sleeps.Add(ms); now += ms; }),
            "non-transient EventLogException");
        Require(calls == 1 && sleeps.Count == 0, "non-transient error must not retry");

        // Occupied console before sleep stops immediately
        calls = 0;
        sleeps.Clear();
        now = 0;
        ExpectThrows<EventLogException>(() =>
            Compatibility.RetryBootHistory(
                () => { calls++; throw new SampleError(1722); },
                () => true, () => now, ms => { sleeps.Add(ms); now += ms; }),
            "occupied before sleep");
        Require(calls == 1 && sleeps.Count == 0, "occupied console must stop retry before sleep");

        // Console becomes occupied during sleep: stops without retrying step
        calls = 0;
        sleeps.Clear();
        now = 0;
        bool userArrived = false;
        ExpectThrows<EventLogException>(() =>
            Compatibility.RetryBootHistory(
                () => { calls++; throw new SampleError(1722); },
                () => userArrived, () => now, ms => { sleeps.Add(ms); now += ms; userArrived = true; }),
            "occupied during sleep");
        Require(calls == 1 && sleeps.Count == 1, "occupied console after sleep must not invoke step again");

        // Timeout exhaustion caps final sleep to remaining budget and stops
        calls = 0;
        sleeps.Clear();
        now = 0;
        ExpectThrows<EventLogException>(() =>
            Compatibility.RetryBootHistory(
                () => { calls++; throw new SampleError(1722); },
                () => false, () => now, ms => { sleeps.Add(ms); now += ms; },
                timeoutMs: 550, intervalMs: 200),
            "timeout exhaustion");
        Require(calls == 4 && sleeps.Count == 3 && sleeps[0] == 200 && sleeps[1] == 200 && sleeps[2] == 150 && now == 550,
                "timeout budget must cap final sleep and stop");

        // Backwards clock fails closed immediately
        calls = 0;
        sleeps.Clear();
        long[] ticks = { 1000, 900 };
        int tickIdx = 0;
        ExpectThrows<EventLogException>(() =>
            Compatibility.RetryBootHistory(
                () => { calls++; throw new SampleError(1722); },
                () => false, () => ticks[tickIdx++], ms => { sleeps.Add(ms); }),
            "backwards clock");
        Require(calls == 1 && sleeps.Count == 0, "backwards clock must fail closed immediately");

        // Oversleep past timeout budget stops without invoking step again
        calls = 0;
        sleeps.Clear();
        now = 0;
        ExpectThrows<EventLogException>(() =>
            Compatibility.RetryBootHistory(
                () => { calls++; throw new SampleError(1722); },
                () => false, () => now, ms => { sleeps.Add(ms); now += ms + 500; },
                timeoutMs: 550, intervalMs: 200),
            "oversleep past budget");
        Require(calls == 1 && sleeps.Count == 1, "oversleep past deadline must not invoke step again");

        Console.WriteLine(checks + " boot retry checks passed");
    }
}
