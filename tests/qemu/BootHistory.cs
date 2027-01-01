// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics.Eventing.Reader;

// Shared by the diagnostic service and observer. Write one value after
// refusal. Never forward exception messages, event contents or account data.
internal static class BootHistory
{
    internal sealed class MissingRecord : InvalidOperationException
    {
        internal readonly bool MissingId;

        internal MissingRecord(bool missingId) : base("Cannot verify the latest Windows boot.")
        {
            MissingId = missingId;
        }
    }

    internal static int Failure(bool readBoot, Exception error)
    {
        if (readBoot) return 2;
        var missing = error as MissingRecord;
        if (missing != null) return missing.MissingId ? 4 : 3;
        if (error is UnauthorizedAccessException) return 5;
        if (error is EventLogException) return 6;
        return 1;
    }

    internal static string Describe(object value)
    {
        if (value == null) return "unattributed";
        if (!(value is int)) return "unknown";
        switch ((int)value)
        {
            case 1: return "last_boot_failed";
            case 2: return "restart_check_failed";
            case 3: return "last_boot_failed reason=no_record";
            case 4: return "last_boot_failed reason=no_record_id";
            case 5: return "last_boot_failed reason=access_denied";
            case 6: return "last_boot_failed reason=event_log_error";
            default: return "unknown";
        }
    }
}
