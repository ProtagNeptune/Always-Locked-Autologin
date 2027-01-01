// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.Serialization;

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

    // Keep the reason, service snapshot and Win32 code in one volatile DWORD.
    // A missing snapshot or unavailable code is zero. Older images wrote 6.
    const int EventLogDetails = 6 << 24;
    static readonly string[] States = {
        "unknown", "stopped", "starting", "stopping", "running", "continuing", "pausing", "paused"
    };

    static int EventLogCode(EventLogException error)
    {
        // .NET Framework exposes no public ErrorCode property. Read only the
        // integer from its in-memory exception metadata. Never persist the bag.
        try
        {
            var info = new SerializationInfo(typeof(EventLogException), new FormatterConverter());
            error.GetObjectData(info, new StreamingContext(StreamingContextStates.Other));
            var fields = info.GetEnumerator();
            while (fields.MoveNext())
                if (fields.Name == "errorCode" && fields.Value is int)
                {
                    int code = (int)fields.Value;
                    return code > 0 && code <= UInt16.MaxValue ? code : 0;
                }
        }
        catch (Exception) { }
        return 0;
    }

    internal static int Failure(bool readBoot, Exception error, Func<int> readService = null)
    {
        if (readBoot) return 2;
        var missing = error as MissingRecord;
        if (missing != null) return missing.MissingId ? 4 : 3;
        if (error is UnauthorizedAccessException) return 5;
        var logError = error as EventLogException;
        if (logError != null)
        {
            int state = 0;
            try { if (readService != null) state = readService(); }
            catch (Exception) { }
            if (state < 0 || state >= States.Length) state = 0;
            int code = EventLogCode(logError);
            return state == 0 && code == 0 ? 6 : EventLogDetails | (state << 16) | code;
        }
        return 1;
    }

    internal static string Describe(object value)
    {
        if (value == null) return "unattributed";
        if (!(value is int)) return "unknown";
        int reason = (int)value;
        if ((reason & ~0x7ffff) == EventLogDetails)
        {
            int code = reason & 0xffff;
            return "last_boot_failed reason=event_log_error win32=" +
                   (code == 0 ? "unknown" : code.ToString(System.Globalization.CultureInfo.InvariantCulture)) +
                   " eventlog_after=" + States[(reason >> 16) & 7];
        }
        switch (reason)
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
