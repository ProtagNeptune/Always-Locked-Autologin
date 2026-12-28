using System;
using System.Globalization;
using System.Diagnostics.Eventing.Reader;
using Microsoft.Win32;

internal enum UpdateMode { PauseAny, PauseBuild, Continue, Uninstall }
internal enum Decision { Allow, Pause, Unknown, Remove }

internal static class Compatibility
{
    const string Windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    const string Lab = @"SOFTWARE\HomeRecoveryLab";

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
                throw new InvalidOperationException("Cannot verify the latest Windows boot.");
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
#endif

    internal static bool ValidPendingTrial()
    {
        UpdateMode mode;
        using (var key = Registry.LocalMachine.OpenSubKey(Lab))
            return key != null && (key.GetValue("TrialBoot") as long?) == LastBoot() &&
                   Evaluate(out mode) == Decision.Allow && mode == UpdateMode.PauseAny;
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
#if OWNER_TRIAL
                if (mode != UpdateMode.PauseAny) return Decision.Unknown;
#endif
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
