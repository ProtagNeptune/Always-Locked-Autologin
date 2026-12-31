// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

// Windows owns ARSO. The app never changes the ARSO policy, reads Windows'
// stored credentials or treats a preparation event as proof of a lock.
internal static class RestartSignOn
{
    const string Log = "Microsoft-Windows-LSA/Operational";
    const string Preparations = "*[System[EventID=320 or EventID=322]]";
    const string Accounts = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\UserARSO\";

    // The Settings switch is per account. An administrator removing the
    // trial in Safe Mode may be different from the account that installed it.
    internal static void SetEnabled(string sid, bool enabled)
    {
        string account = new SecurityIdentifier(sid).Value;
        using (var key = Registry.LocalMachine.CreateSubKey(Accounts + account))
        {
            int optOut = enabled ? 0 : 1;
            if (!Object.Equals(key.GetValue("OptOut"), optOut))
                key.SetValue("OptOut", optOut, RegistryValueKind.DWord);
            key.Flush();
        }
    }

    internal static bool HistoryEnabled()
    {
        using (var config = new EventLogConfiguration(Log))
            return config.IsEnabled;
    }

    // Setup and removal only. Boot-time checks must never turn logging back
    // on and mistake a gap in the history for an unprepared restart.
    internal static void SetHistoryEnabled(bool enabled)
    {
        using (var config = new EventLogConfiguration(Log))
        {
            if (config.IsEnabled == enabled) return;
            config.IsEnabled = enabled;
            config.SaveChanges();
        }
        if (HistoryEnabled() != enabled)
            throw new InvalidOperationException("Windows could not change the LSA Operational log setting.");
    }

    // Compare the last relevant record with the one at setup. A past ARSO
    // restart must not veto an unrelated later trial. Success (320) and
    // failed preparation (322) both rule out a second attempt by this app.
    internal static string Checkpoint()
    {
        return Record(Preparations, true);
    }

    static string Record(string filter, bool reverse)
    {
        if (!HistoryEnabled())
            throw new InvalidOperationException("Windows restart sign-in history is unavailable.");
        var q = new EventLogQuery(Log, PathType.LogName, filter) { ReverseDirection = reverse };
        using (var reader = new EventLogReader(q))
        using (var last = reader.ReadEvent())
        {
            if (last == null) return "empty";
            if (!last.RecordId.HasValue || !last.TimeCreated.HasValue)
                throw new InvalidDataException("Cannot check Windows restart sign-in history.");
            return String.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}/{1}/{2}",
                                 last.Id, last.RecordId.Value, last.TimeCreated.Value.ToUniversalTime().Ticks);
        }
    }

    // Zero means unchanged. Missing or unreadable history cannot authorise
    // the provider, even if Windows has not opened a session yet.
    internal static int Change(RegistryKey key)
    {
        string saved = key.GetValue("ArsoCheckpoint") as string;
        if (String.IsNullOrEmpty(saved)) return -1;
        string current;
        try { current = Checkpoint(); }
        catch (Exception) { return -1; }
        return Compare(saved, current);
    }

    static int Compare(string saved, string current)
    {
        if (current == saved) return 0;
        if (current.StartsWith("320/", StringComparison.Ordinal)) return 320;
        if (current.StartsWith("322/", StringComparison.Ordinal)) return 322;
        return -1;
    }

    // A hard reset can roll the System log back past the last flushed
    // registry write. Record IDs can repeat or decrease. Pair the ID with
    // the boot event's UTC time and persist the decision with that pair.
    const string History = "RecurringBoot";

    // Save a second, more recent record from the same channel alongside
    // the ARSO event. Read it first so it cannot cover a later preparation.
    // Old installations have only the ARSO event and get no rollover exception.
    static string RecurringCheckpoint()
    {
        string tail = Record("*", true);
        string current = Checkpoint();
        return current == "empty" || tail == current ? current : current + "|" + tail;
    }

    static long RecordNumber(string record)
    {
        string[] fields = record.Split('/');
        long id, ticks;
        return fields.Length == 3 &&
            Int64.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0 &&
            Int64.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks) && ticks > 0
            ? id : 0;
    }

    // Keep the proof in the same registry write as the boot decision.
    // Only a later, distinct boot can use the new empty baseline.
    const string Rolled = "rolled:";

    internal static int DecideBoot(string previous, string current, Func<string, bool, string> read,
                                   out string checkpoint)
    {
        if (previous.StartsWith(Rolled, StringComparison.Ordinal)) previous = "empty";
        int decision = CompareRecurring(previous, current, read);
        checkpoint = decision == 0 && current == "empty" && previous != "empty"
            ? Rolled + previous : current;
        return decision;
    }

    internal static int CompareRecurring(string saved, string current, Func<string, bool, string> read)
    {
        if (saved.StartsWith(Rolled, StringComparison.Ordinal))
        {
            // Even the original preparation reappearing contradicts the rollover.
            if (current != "empty") return -1;
            saved = saved.Substring(Rolled.Length);
            if (saved.Split('|')[0] == "empty") return -1;
        }
        string[] prior = saved.Split('|');
        int decision = Compare(prior[0], current.Split('|')[0]);
        if (decision != -1 || prior.Length != 2 || current != "empty") return decision;

        // A circular log can discard the old preparation between service
        // startup and submission. Require a retained, identical later event
        // and a log whose oldest record has advanced past the preparation.
        // Recheck for new preparations after establishing continuity.
        long old = RecordNumber(prior[0]), anchor = RecordNumber(prior[1]);
        if ((!prior[0].StartsWith("320/", StringComparison.Ordinal) &&
             !prior[0].StartsWith("322/", StringComparison.Ordinal)) ||
            old == 0 || anchor <= old || RecordNumber(read("*", false)) <= old) return -1;
        // Ask for the newest of the witness and all preparations together.
        // A clear must not look like a successful empty preparation query.
        string filter = "*[System[EventRecordID=" + anchor.ToString(CultureInfo.InvariantCulture) +
                        " or EventID=320 or EventID=322]]";
        string latest = read(filter, true);
        if (latest.StartsWith("320/", StringComparison.Ordinal)) return 320;
        if (latest.StartsWith("322/", StringComparison.Ordinal)) return 322;
        return latest == prior[1] ? 0 : -1;
    }

    internal static void Initialise(RegistryKey key)
    {
        long boot = Compatibility.LastBoot();
        Save(key, boot, Compatibility.BootTime(boot), RecurringCheckpoint(), -1);
    }

    static void Save(RegistryKey key, long boot, long ticks, string checkpoint, int decision)
    {
        key.SetValue(History, new[] { boot.ToString(CultureInfo.InvariantCulture), checkpoint,
            decision.ToString(CultureInfo.InvariantCulture), ticks.ToString(CultureInfo.InvariantCulture) },
            RegistryValueKind.MultiString);
        key.Flush();
    }

    internal static void BeginBoot(RegistryKey key, long boot, bool occupied)
    {
        var saved = key.GetValue(History) as string[];
        long ticks = Compatibility.BootTime(boot);
        long previous, previousTicks;
        if (saved == null || saved.Length != 4 || !Int64.TryParse(saved[0], out previous) ||
            previous <= 0 || String.IsNullOrEmpty(saved[1]) || !Int64.TryParse(saved[3], out previousTicks) ||
            previousTicks <= 0 || ticks < previousTicks || (ticks == previousTicks && boot != previous))
            throw new InvalidDataException("Cannot verify the previous boot.");
        if (ticks > previousTicks)
        {
            string current;
            int decision = DecideBoot(saved[1], RecurringCheckpoint(), Record, out current);
            if (occupied && decision == 0) decision = -1;
            Save(key, boot, ticks, current, decision);
            if (!occupied && decision == 0) return;
        }
        else if (!occupied && saved[2] == "0") return;

        // Native or manual sign-in can bypass the provider. A later sign-out
        // or unlock in the same boot must never start another attempt.
        using (key.CreateSubKey("used.once", RegistryKeyPermissionCheck.ReadWriteSubTree,
                                RegistryOptions.Volatile)) {}
    }

    internal static bool AllowRecurring(RegistryKey key, long boot, long ticks)
    {
        var saved = key.GetValue(History) as string[];
        return key.GetValue("TrialBoot") == null && saved != null && saved.Length == 4 &&
               saved[0] == boot.ToString(CultureInfo.InvariantCulture) &&
               saved[3] == ticks.ToString(CultureInfo.InvariantCulture) &&
               saved[2] == "0" && CompareRecurring(saved[1], Checkpoint(), Record) == 0;
    }
}
