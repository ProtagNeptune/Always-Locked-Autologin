using System;
using System.Globalization;
using Microsoft.Win32;

internal enum UpdateMode { PauseAny, PauseBuild, Continue, Uninstall }
internal enum Decision { Allow, Pause, Unknown, Remove }

internal static class Compatibility
{
    const string Windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    const string Lab = @"SOFTWARE\HomeRecoveryLab";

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
