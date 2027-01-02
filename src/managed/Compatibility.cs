// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Globalization;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.Serialization;
using Microsoft.Win32;

internal enum UpdateMode { PauseAny, PauseBuild, Continue, Uninstall }
internal enum Decision { Allow, Pause, Unknown, Remove }

internal static class Compatibility
{
    const string Windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    const string Lab = @"SOFTWARE\HomeRecoveryLab";

    // .NET Framework exposes no public Win32 error code on EventLogException.
    // Read only the numeric code from its serialization metadata.
    internal static int EventLogErrorCode(EventLogException error)
    {
        if (error == null) return 0;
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

    // Retry only transient RPC startup errors while Windows Event Log finishes
    // starting. Never retry access errors, missing records or occupied consoles.
    internal static bool IsTransientEventLogError(Exception error)
    {
        int code = EventLogErrorCode(error as EventLogException);
        return code == 1722 || code == 1753;
    }

    internal static void RetryBootHistory(Action step, Func<bool> occupied, Func<long> nowMs,
                                          Action<int> sleep, long timeoutMs = 15000, int intervalMs = 250)
    {
        long start = nowMs();
        while (true)
        {
            try
            {
                step();
                return;
            }
            catch (Exception error)
            {
                if (!IsTransientEventLogError(error)) throw;
                if (occupied != null && occupied()) throw;
                long elapsed = nowMs() - start;
                if (elapsed < 0 || elapsed >= timeoutMs) throw;
                long remaining = timeoutMs - elapsed;
                int delay = (int)(remaining < intervalMs ? remaining : intervalMs);
                if (delay <= 0) throw;
                sleep(delay);
                if (occupied != null && occupied()) throw;
                elapsed = nowMs() - start;
                if (elapsed < 0 || elapsed > timeoutMs) throw;
            }
        }
    }

    static EventLogReader BootEvents()
    {
        return new EventLogReader(new EventLogQuery("System", PathType.LogName,
            "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]")
            { ReverseDirection = true });
    }

    internal static long LastBoot()
    {
        using (var reader = BootEvents())
        using (var latest = reader.ReadEvent())
        {
            if (latest == null || !latest.RecordId.HasValue)
#if LAB_OBSERVE_SIGN_IN
                throw new BootHistory.MissingRecord(latest != null);
#else
                throw new InvalidOperationException("Cannot verify the latest Windows boot.");
#endif
            return latest.RecordId.Value;
        }
    }

#if OWNER_TRIAL
    internal static long BootTime(long record)
    {
        using (var reader = BootEvents())
        using (var latest = reader.ReadEvent())
        {
            if (latest == null || latest.RecordId != record || !latest.TimeCreated.HasValue)
                throw new InvalidOperationException("Cannot verify the Windows boot time.");
            return latest.TimeCreated.Value.ToUniversalTime().Ticks;
        }
    }

    static bool TrialOrigin(RegistryKey key, long? record, DateTime? time)
    {
        return record.HasValue && record.Value > 0 && time.HasValue &&
               (key.GetValue("TrialBoot") as long?) == record.Value &&
               (key.GetValue("TrialBootUtc") as long?) == time.Value.ToUniversalTime().Ticks;
    }

    internal static bool ScheduledHere(RegistryKey key)
    {
        using (var history = BootEvents())
        using (var latest = history.ReadEvent())
            return latest != null && TrialOrigin(key, latest.RecordId, latest.TimeCreated);
    }
#endif

    internal static bool ValidPendingTrial()
    {
        UpdateMode mode;
        using (var key = Registry.LocalMachine.OpenSubKey(Lab))
#if OWNER_TRIAL
            return key != null && ScheduledHere(key) && Evaluate(out mode) == Decision.Allow;
#else
            return key != null && (key.GetValue("TrialBoot") as long?) == LastBoot() &&
                   Evaluate(out mode) == Decision.Allow;
#endif
    }

    // A boot without a provider must not defer the trial until a later boot.
    internal static bool ValidAttempt()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(Lab))
        {
            var mode = key.GetValue("SignInMode") as int?;
#if !OWNER_TRIAL
            if (mode == 0) return key.GetValue("TrialBoot") == null;
#else
            // Repeat this check before the vault is opened and again before
            // submission, even when the provider claimed the attempt first.
            if (mode == 0)
            {
                using (var history = BootEvents())
                using (var latest = history.ReadEvent())
                {
                    if (latest == null || !latest.RecordId.HasValue || !latest.TimeCreated.HasValue) return false;
                    int type = Convert.ToInt32(latest.Properties[0].Value);
                    return (type == 0 || type == 1) &&
                           RestartSignOn.AllowRecurring(key, latest.RecordId.Value,
                                                        latest.TimeCreated.Value.ToUniversalTime().Ticks);
                }
            }
            if (RestartSignOn.Change(key) != 0) return false;
#endif
            if (mode != 2) return false;
            var baseline = key.GetValue("TrialBoot") as long?;
            using (var reader = BootEvents())
            using (var current = reader.ReadEvent())
            using (var previous = reader.ReadEvent())
                return baseline.HasValue && current != null && previous != null &&
#if OWNER_TRIAL
                       TrialOrigin(key, previous.RecordId, previous.TimeCreated) &&
                       current.TimeCreated.HasValue && current.TimeCreated.Value.ToUniversalTime() >
                           previous.TimeCreated.Value.ToUniversalTime() &&
#endif
                       previous.RecordId == baseline && current.RecordId > baseline &&
                       (Convert.ToInt32(current.Properties[0].Value) == 0 ||
                        Convert.ToInt32(current.Properties[0].Value) == 1);
        }
    }

    static Version Read(RegistryKey key)
    {
        if (key == null || key.GetValueKind("CurrentBuild") != RegistryValueKind.String) return null;
        var build = key.GetValue("CurrentBuild") as string;
        var revision = key.GetValue("UBR") as int?;
        int number;
        if (!Int32.TryParse(build, NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
            number <= 0 || number.ToString(CultureInfo.InvariantCulture) != build ||
            !revision.HasValue || revision.Value < 0) return null;
        return new Version(number, revision.Value);
    }

    internal static Version Current()
    {
        try { using (var key = Registry.LocalMachine.OpenSubKey(Windows)) return Read(key); }
        catch (Exception) { return null; }
    }

    internal static Decision Evaluate(out UpdateMode mode)
    {
        mode = UpdateMode.PauseAny;
        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(Lab))
            {
                var previous = Read(key);
                var current = Current();
                var choice = key.GetValue("UpdateMode") as int?;
                if (!choice.HasValue || !Enum.IsDefined(typeof(UpdateMode), choice.Value))
                    return Decision.Unknown;
                mode = (UpdateMode)choice.Value;
                if (previous == null || current == null) return Decision.Unknown;
                if (previous.Equals(current) || mode == UpdateMode.Continue ||
                    (mode == UpdateMode.PauseBuild && previous.Major == current.Major))
                    return Decision.Allow;
                return mode == UpdateMode.Uninstall ? Decision.Remove : Decision.Pause;
            }
        }
        catch (Exception) { return Decision.Unknown; }
    }

    internal static void Save(Version current, UpdateMode mode)
    {
        using (var key = Registry.LocalMachine.OpenSubKey(Lab, true))
        {
            key.SetValue("CurrentBuild", current.Major.ToString(CultureInfo.InvariantCulture));
            key.SetValue("UBR", current.Minor);
            key.SetValue("UpdateMode", (int)mode);
            key.Flush();
        }
    }
}
