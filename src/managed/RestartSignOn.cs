using System;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

// Windows owns ARSO. The app never changes the ARSO policy, reads Windows'
// stored credentials or treats a preparation event as proof of a lock.
internal static class RestartSignOn
{
    const string Log = "Microsoft-Windows-LSA/Operational";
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

    // Compare the last relevant record with the one at setup. A past ARSO
    // restart must not veto an unrelated later trial. Success (320) and
    // failed preparation (322) both rule out a second attempt by this app.
    internal static string Checkpoint()
    {
        using (var config = new EventLogConfiguration(Log))
            if (!config.IsEnabled)
                throw new InvalidOperationException("Windows restart sign-in history is unavailable.");
        var q = new EventLogQuery(Log, PathType.LogName, "*[System[EventID=320 or EventID=322]]")
            { ReverseDirection = true };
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
        if (current == saved) return 0;
        if (current.StartsWith("320/", StringComparison.Ordinal)) return 320;
        if (current.StartsWith("322/", StringComparison.Ordinal)) return 322;
        return -1;
    }
}
