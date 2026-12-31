// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

// The trial belongs to the interactive administrator. Removal must work even
// if the target account, its password or the Windows revision has changed.
internal static class OwnerTrial
{
    [DllImport("kernel32.dll")]
    static extern bool IsWow64Process2(IntPtr process, out ushort machine, out ushort native);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info,
                                                   out IntPtr data, out int size);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr data);
    [DllImport("kernel32.dll")]
    static extern int WTSGetActiveConsoleSessionId();

    static string SessionName(int session, int info)
    {
        IntPtr data;
        int size;
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, info, out data, out size))
            throw new InvalidOperationException("Cannot check the Windows console account.");
        try { return size > 2 ? Marshal.PtrToStringUni(data) : ""; }
        finally { WTSFreeMemory(data); }
    }

    internal static void RequireAdministrator()
    {
        using (var user = WindowsIdentity.GetCurrent())
            if (!Environment.Is64BitProcess || !Environment.UserInteractive || user.IsSystem ||
                !new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                throw new InvalidOperationException("Open the manager as an administrator.");
    }

    internal static GuestAccount Current()
    {
        RequireAdministrator();
        if (Recovery.SafeMode)
            throw new InvalidOperationException("Safe Mode allows removal only.");
        var version = Compatibility.Current();
        ushort machine, native;
        if (version == null || version.Major < 16299 ||
            !IsWow64Process2(new IntPtr(-1), out machine, out native) || native != 0x8664 || machine != 0)
            throw new InvalidOperationException("Setup needs native x64 Windows 10 (1709 or later) or Windows 11.");
        // The backup logon script passes the quoted path to cmd.exe.
        if (Bench.Root.Length > 210 || Array.Exists(Bench.Root.ToCharArray(),
                c => c > 127 || c == '%' || c == '!'))
            throw new InvalidOperationException("The backup script cannot use this Program Files path.");
        int session = WTSGetActiveConsoleSessionId();
        using (var process = Process.GetCurrentProcess())
            if (session <= 0 || process.SessionId != session)
                throw new InvalidOperationException("Open the manager at the computer, in your own session.");
        using (var user = WindowsIdentity.GetCurrent())
        {
            string sid = user.User.Value;
            string name = Recovery.ResolveLocalUser(sid);
            // WTSUserName, WTSDomainName. Elevation using another user's
            // password must never silently select that administrator.
            string interactive = SessionName(session, 5);
            string authority = SessionName(session, 7);
            if (String.IsNullOrEmpty(name) || String.IsNullOrEmpty(interactive) ||
                String.IsNullOrEmpty(authority) || !user.User.IsAccountSid() ||
                !new NTAccount(authority, interactive).Translate(typeof(SecurityIdentifier)).Equals(user.User))
                throw new InvalidOperationException("Only the signed-in administrator can set up automatic sign-in.");
            return new GuestAccount { Name = name, Sid = sid };
        }
    }

    internal static void RequireTarget(GuestAccount chosen, bool installed)
    {
        var current = Current();
        if (chosen == null || chosen.Sid != current.Sid || chosen.Name != current.Name)
            throw new InvalidOperationException("The selected account changed. Reopen the manager.");
        if (GuestSetup.Installed() != installed || (installed &&
            (!GuestSetup.Complete() || GuestSetup.AccountSid() != current.Sid)))
            throw new InvalidOperationException("The installation or account changed. Reopen the manager.");
    }
}
