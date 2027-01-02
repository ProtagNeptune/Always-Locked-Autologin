// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

// Never load an offline profile. A missing hive is normal before sign-in.
// An absent restriction says nothing about the next boot's lock state.
internal static class LockPolicy
{
    const string Policy = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    const string Unknown = "Cannot check whether Windows allows this account to lock the computer.";
    const int FileNotFound = 2;
    const int KeyRead = 0x20019;
    const uint DwordOnly = 0x10; // RRF_RT_REG_DWORD

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegOpenKeyEx(IntPtr root, string path, uint options, int access,
                                    out SafeRegistryHandle key);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegGetValue(SafeRegistryHandle key, string path, string name, uint flags,
                                  IntPtr type, out uint data, ref uint size);

    internal static void Validate(int status, uint size, uint data)
    {
        if (status == FileNotFound) return;
        if (status != 0 || size != sizeof(uint) || data > 1)
            throw new InvalidOperationException(Unknown);
        if (data != 0)
            throw new InvalidOperationException("Windows policy prevents this account from locking the computer.");
    }

    internal static bool ProfileLoaded(int status)
    {
        if (status == FileNotFound) return false;
        if (status != 0) throw new InvalidOperationException(Unknown);
        return true;
    }

    internal static bool CheckLoadedProfile(string sid)
    {
        if (String.IsNullOrEmpty(sid)) throw new InvalidOperationException(Unknown);
        SafeRegistryHandle user;
        int opened = RegOpenKeyEx(new IntPtr((int)RegistryHive.Users), sid, 0, KeyRead, out user);
        using (user)
        {
            if (!ProfileLoaded(opened)) return false;
            uint size = sizeof(uint), data;
            int status = RegGetValue(user, Policy, "DisableLockWorkstation", DwordOnly,
                                     IntPtr.Zero, out data, ref size);
            Validate(status, size, data);
            return true;
        }
    }

    internal static void RequireLockAllowed(string sid)
    {
        if (!CheckLoadedProfile(sid)) throw new InvalidOperationException(Unknown);
    }
}

// Only the service loop owns this latch. Keep refusing if saving the pause
// fails, even if Windows unloads the profile or the policy changes again.
internal sealed class LockPolicyWatch
{
    internal bool Blocked { get; private set; }

    internal bool Conflict(Func<bool> checkLoadedProfile)
    {
        if (!Blocked)
        {
            try { checkLoadedProfile(); }
            catch (Exception) { Blocked = true; }
        }
        return Blocked;
    }
}
