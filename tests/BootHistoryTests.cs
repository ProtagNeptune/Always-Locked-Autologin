// SPDX-License-Identifier: GPL-2.0-or-later
// Compile with qemu/BootHistory.cs. Uses synthetic exceptions only.
using System;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.Serialization;

internal static class BootHistoryTests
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

    static void Check(object value, string expected)
    {
        checks++;
        if (BootHistory.Describe(value) != expected)
            throw new Exception("Unexpected boot diagnostic in check " + checks);
    }

    static void Main()
    {
        Check(null, "unattributed");
        Check("1", "unknown");
        Check(0, "unknown");
        Check(7, "unknown");
        Check(1, "last_boot_failed");
        Check(2, "restart_check_failed");
        Check(BootHistory.Failure(false, new BootHistory.MissingRecord(false)), "last_boot_failed reason=no_record");
        Check(BootHistory.Failure(false, new BootHistory.MissingRecord(true)), "last_boot_failed reason=no_record_id");
        Check(BootHistory.Failure(false, new UnauthorizedAccessException("private")), "last_boot_failed reason=access_denied");
        Check(BootHistory.Failure(false, new EventLogException("private")), "last_boot_failed reason=event_log_error");
        Check(BootHistory.Failure(false, new InvalidOperationException("private")), "last_boot_failed");
        Check(BootHistory.Failure(true, new EventLogException("private")), "restart_check_failed");
        const string prefix = "last_boot_failed reason=event_log_error win32=";
        Check(6, "last_boot_failed reason=event_log_error");
        Check(BootHistory.Failure(false, new SampleError(1722), () => 2), prefix + "1722 eventlog_after=starting");
        Check(BootHistory.Failure(false, new SampleError(1753), () => 4), prefix + "1753 eventlog_after=running");
        Check(BootHistory.Failure(false, new SampleError(5), () => { throw new Exception("private"); }),
              prefix + "5 eventlog_after=unknown");
        Check(BootHistory.Failure(false, new SampleError(null), () => 1), prefix + "unknown eventlog_after=stopped");
        Check(BootHistory.Failure(false, new SampleError("1722"), () => 8), "last_boot_failed reason=event_log_error");
        Check(BootHistory.Failure(false, new SampleError(-1), () => -1), "last_boot_failed reason=event_log_error");
        Check(BootHistory.Failure(false, new SampleError(65536)), "last_boot_failed reason=event_log_error");
        Check(0x06080001, "unknown");
        bool called = false;
        Check(BootHistory.Failure(true, new SampleError(1722), () => { called = true; return 4; }), "restart_check_failed");
        if (called) throw new Exception("Unexpected service query for a later failure");
        Console.WriteLine(checks + " boot history checks passed");
    }
}
