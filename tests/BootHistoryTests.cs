// SPDX-License-Identifier: GPL-2.0-or-later
// Compile with qemu/BootHistory.cs. Uses synthetic exceptions only.
using System;
using System.Diagnostics.Eventing.Reader;

internal static class BootHistoryTests
{
    static int checks;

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
        Console.WriteLine(checks + " boot history checks passed");
    }
}
