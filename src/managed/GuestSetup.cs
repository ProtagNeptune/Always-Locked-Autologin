// SPDX-License-Identifier: GPL-2.0-or-later
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;

internal sealed class GuestAccount
{
    internal string Name, Sid;
    public override string ToString() { return Name; }
}

// The ordinary lab manager and the current-account trial have different
// installation and recovery rules. Neither manages the other's files.
internal static class GuestSetup
{
    internal const string Title = "Always Locked Autologin";
    static readonly string Root = Bench.Root;
    const string Service = "BenchWatch";
    static readonly string Command = "\"" + Root + "Watch.exe\" watch";
#if OWNER_TRIAL
    const string Owner = "Windows manager 4";
    const string Previous = "Windows manager 3";
    const string OldOwner = "One-boot owner trial 1";
#else
    const string Owner = "HomeLab manager 3";
#endif
    const string Legacy = "HomeLab manager 1";
    const string Cls = "{9A4F6C37-4699-4D70-8215-6F5097CD3F2A}";
    const string Com = @"SOFTWARE\Classes\CLSID\" + Cls;
    const string Provider = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\" + Cls;
    const string Lab = @"SOFTWARE\HomeRecoveryLab";
    const string SystemPolicy = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    const string Windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    const string Script = "observe.cmd";
    static readonly string Body = "@echo off\r\nstart \"\" /wait \"" + Root + "Entry.exe\"\r\n";
    static readonly string[] LabPolicies = { "RunLogonScriptSync", "DisableAutomaticRestartSignOn" };
#if OWNER_TRIAL
    const string RestoreLog = "restore-lsa-off";
    // Older managers did change ARSO. Keep their undo journal usable.
    static readonly string[] Policies = { "RunLogonScriptSync" };
    static string[] UndoPolicies
    {
        get { return File.ReadAllText(Root + "owner") == OldOwner ? LabPolicies : Policies; }
    }
#else
    static readonly string[] Policies = LabPolicies;
    static readonly string[] UndoPolicies = LabPolicies;
#endif
    static readonly string[] Modules = { "Watch.exe", "Entry.exe", "Helper.exe", "LabView.dll",
#if OWNER_TRIAL
        "Notice.exe",
#endif
    };
    static readonly string Repl = Path.Combine(Environment.SystemDirectory, "Repl");
    static readonly string[] Folders = { Repl, Repl + @"\Imports", Repl + @"\Import",
                                        Repl + @"\Imports\Scripts", Repl + @"\Import\Scripts" };

    static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    static bool Matches(string query, string field, string prefix)
    {
        using (var search = new ManagementObjectSearcher(query))
        using (var rows = search.Get())
            foreach (ManagementObject item in rows)
                if (Convert.ToString(item[field]).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
        return false;
    }

    internal static void CheckGuest() { CheckIdentity(false); }

    static void CheckIdentity(bool service)
    {
#if OWNER_TRIAL
        if (!service) OwnerTrial.RequireAdministrator();
        else
            using (var user = WindowsIdentity.GetCurrent())
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
                Require(user.IsSystem && process.SessionId == 0 &&
                        String.Equals(process.MainModule.FileName, Root + "Watch.exe", StringComparison.OrdinalIgnoreCase),
                        "Only the installed service may perform automatic removal.");
#else
        using (var id = WindowsIdentity.GetCurrent())
        using (var os = Registry.LocalMachine.OpenSubKey(Windows))
            Require(Environment.MachineName.Equals("HomeLab", StringComparison.OrdinalIgnoreCase) &&
                    (service ? id.IsSystem : Environment.UserName == "LabUser") && Environment.Is64BitProcess &&
                    new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator) &&
                    (string)os.GetValue("EditionID") == "Core" &&
                    Recovery.HasLabFirmware() &&
                    (Recovery.SafeMode || Matches("SELECT Model FROM Win32_DiskDrive", "Model", "QEMU")),
                    "This build only runs as the recovery administrator in the disposable HomeLab QEMU guest.");
#endif
    }

    internal static List<GuestAccount> Accounts()
    {
#if OWNER_TRIAL
        return new List<GuestAccount> { OwnerTrial.Current() };
#else
        Require(!Recovery.SafeMode, "Only uninstall is available in Safe Mode.");
        var list = new List<GuestAccount>();
        using (var search = new ManagementObjectSearcher(
            "SELECT Name,SID FROM Win32_UserAccount WHERE LocalAccount=True AND Disabled=False"))
        using (var rows = search.Get())
            foreach (ManagementObject row in rows)
            {
                string name = (string)row["Name"], sid = (string)row["SID"];
                if (!name.Equals("LabUser", StringComparison.OrdinalIgnoreCase) &&
                    Int32.Parse(sid.Substring(sid.LastIndexOf('-') + 1)) >= 1000)
                    list.Add(new GuestAccount { Name = name, Sid = sid });
            }
        return list;
#endif
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool LogonUser(string name, string domain, IntPtr password, int type, int provider,
                                 out IntPtr token);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    static void Verify(GuestAccount account, SecureString password)
    {
        Require(account != null && Accounts().Exists(a => a.Sid == account.Sid && a.Name == account.Name),
                "The Windows account changed. Reopen the manager.");
        Require(password.Length > 0 && password.Length <= LabVault.Limit, "Enter the Windows account password.");
        IntPtr token = IntPtr.Zero, copy = Marshal.SecureStringToGlobalAllocUnicode(password);
        try
        {
            Require(LogonUser(account.Name, Environment.MachineName, copy, 2, 0, out token),
                    "Windows rejected the sign-in. Check the account and password. Nothing changed.");
            using (var identity = new WindowsIdentity(token))
                Require(identity.User.Value == account.Sid, "The account changed. Reopen the manager.");
        }
        finally
        {
            Marshal.ZeroFreeGlobalAllocUnicode(copy);
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct UserInfo
    {
        internal IntPtr Name, Password;
        internal uint Age, Privilege;
        internal IntPtr Home, Comment;
        internal uint Flags;
        internal IntPtr ScriptPath;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetUserGetInfo(string host, string user, int level, out IntPtr result);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetUserSetInfo(string host, string user, int level, ref IntPtr script, out int error);
    [DllImport("netapi32.dll")]
    static extern int NetApiBufferFree(IntPtr result);

    static string ReadScript(string name)
    {
        IntPtr data;
        Require(NetUserGetInfo(null, name, 1, out data) == 0, "Cannot check the account's logon script.");
        try
        {
            var info = (UserInfo)Marshal.PtrToStructure(data, typeof(UserInfo));
            return Marshal.PtrToStringUni(info.ScriptPath) ?? "";
        }
        finally { NetApiBufferFree(data); }
    }

    static void SetScript(string name, string value)
    {
        int error;
        IntPtr p = Marshal.StringToHGlobalUni(value);
        try
        {
            Require(NetUserSetInfo(null, name, 1009, ref p, out error) == 0 && ReadScript(name) == value,
                    "Windows could not change the logon script.");
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    static ManagementObject Find(string type, string name)
    {
        using (var search = new ManagementObjectSearcher("SELECT * FROM " + type + " WHERE Name='" + name + "'"))
        using (var rows = search.Get())
            foreach (ManagementObject item in rows) return item;
        return null;
    }

    static void Invoke(ManagementObject obj, string method, params string[] pairs)
    {
        using (var args = obj.GetMethodParameters(method))
        {
            for (int i = 0; i < pairs.Length; i += 2)
                args[pairs[i]] = pairs[i] == "Type" ? (object)UInt32.Parse(pairs[i+1]) : pairs[i+1];
            using (var result = obj.InvokeMethod(method, args, null))
                Require((uint)result["ReturnValue"] == 0,
                        obj.ClassPath.ClassName + " " + method + " failed (" + result["ReturnValue"] + ").");
        }
    }

    static bool HasKey(string name)
    {
        using (var key = Registry.LocalMachine.OpenSubKey(name)) return key != null;
    }

    internal static bool Installed()
    {
        if (!Directory.Exists(Root)) return false;
        Require((File.GetAttributes(Root) & FileAttributes.ReparsePoint) == 0 && Marked("owner"),
                "The installation folder is already in use.");
        string marker = File.ReadAllText(Root + "owner");
        bool ours = marker == Owner;
#if OWNER_TRIAL
        ours |= marker == Previous || marker == OldOwner || marker == "One-boot owner trial 2";
#else
        ours |= marker == "HomeLab manager 2" || marker == Legacy;
#endif
        Require(ours, "Use the manager that created this installation.");
        return true;
    }

    internal static bool Marked(string name) { return File.Exists(Root + name); }
    static void Mark(string name) { File.WriteAllText(Root + name, Owner); }

    internal static bool Complete()
    {
        try
        {
            string marker = File.ReadAllText(Root + "owner");
            bool editable = marker == Owner;
#if OWNER_TRIAL
            editable |= marker == Previous;
#endif
            return editable && Marked("installed") && Marked("journal") && Marked("TestSid") &&
                   Array.TrueForAll(Modules, name => name == "Notice.exe" || Marked(name)) &&
                   HasKey(@"SYSTEM\CurrentControlSet\Services\" + Service) && BackupReady();
        }
        catch (Exception) { return false; } // Leave removal available after damage.
    }

    internal static string AccountSid() { return File.ReadAllText(Root + "TestSid", Encoding.Unicode); }

    internal static int SignInMode()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(Lab))
            return key == null ? -1 : (key.GetValue("SignInMode") as int? ?? -1);
    }

    static string EntryHash()
    {
        using (var hash = SHA256.Create())
        using (var stream = File.OpenRead(Root + "Entry.exe"))
            return Convert.ToBase64String(hash.ComputeHash(stream));
    }

    // Called on the service loop, including after Fast Startup. A missing
    // script, changed assignment or inactive policy must mean manual sign-in.
    internal static bool BackupReady()
    {
#if OWNER_TRIAL
        if (!Installed() || !Marked("installed") || !Marked("journal")) return false;
#endif
        using (var policy = Registry.LocalMachine.OpenSubKey(SystemPolicy))
            foreach (var name in Policies)
                if (!Object.Equals(policy.GetValue(name), 1)) return false;
        foreach (var folder in new[] { Folders[3], Folders[4] })
        {
            string path = Path.Combine(folder, Script);
            if (new FileInfo(path).Length != Body.Length || File.ReadAllText(path) != Body) return false;
        }
        string user = Recovery.ResolveLocalUser(AccountSid());
        using (var key = Registry.LocalMachine.OpenSubKey(Lab))
            return user != null && ReadScript(user) == Script &&
                   Object.Equals(key.GetValue("EntryHash"), EntryHash());
    }

    internal static void CheckConflicts(GuestAccount account)
    {
#if OWNER_TRIAL
        CheckDataPathFree();
#endif
        foreach (string folder in Folders)
            Require(!File.Exists(folder) && (!Directory.Exists(folder) ||
                    (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0),
                    "The Windows logon script path is in use or redirected.");
        using (var win = Registry.LocalMachine.OpenSubKey(Windows + @"\Winlogon"))
        using (var service = Find("Win32_Service", Service))
        using (var share = Find("Win32_Share", "NETLOGON"))
            Require(service == null && share == null && !HasKey(Com) && !HasKey(Provider) && !HasKey(Lab) &&
                    Convert.ToString(win.GetValue("AutoAdminLogon")) != "1" &&
                    !Directory.Exists(Folders[3]) && !Directory.Exists(Folders[4]) &&
                    !Directory.Exists(Root) && !File.Exists(Root) && ReadScript(account.Name) == "",
                    "Existing sign-in settings or files conflict with setup. Nothing changed.");
    }

    static void Install(GuestAccount account)
    {
        CheckConflicts(account);
        Directory.CreateDirectory(Root);
#if OWNER_TRIAL
        try { LabVault.CreateFolder(); }
        catch { Directory.Delete(Root); throw; }
#else
        Directory.CreateDirectory(Root + "Store");
#endif
        Mark("owner");
        File.WriteAllBytes(Root + "TestSid", Encoding.Unicode.GetBytes(account.Sid));
        File.WriteAllBytes(Root + "recovery.sid", Encoding.Unicode.GetBytes(account.Sid));
        Mark("case.1");
        foreach (string file in Modules)
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(file))
            using (var dest = new FileStream(Root + file, FileMode.CreateNew, FileAccess.Write))
                source.CopyTo(dest);

        // Write the undo information before the first change outside our directory.
        using (var policy = Registry.LocalMachine.OpenSubKey(SystemPolicy, true))
        {
            foreach (string key in Policies)
            {
                object prior = policy.GetValue(key);
                Require(prior == null || prior is int, "Unexpected policy type.");
                File.WriteAllText(Root + key, Convert.ToString(prior));
            }
            for (int i = 0; i < Folders.Length; ++i)
                if (!Directory.Exists(Folders[i])) Mark("folder" + i);
            Mark("journal");
            foreach (string key in Policies) policy.SetValue(key, 1, RegistryValueKind.DWord);
        }

        // Installing or re-enabling during a session must not turn a sign-out into a boot.
        using (var lab = Registry.LocalMachine.CreateSubKey(Lab))
        using (lab.CreateSubKey("used.once", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile)) {}
        foreach (string folder in new[] { Folders[3], Folders[4] })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, Script), Body, Encoding.ASCII);
        }
        SetScript(account.Name, Script);
        using (var svc = new ManagementClass("Win32_Service"))
            Invoke(svc, "Create", "Name", Service, "DisplayName", Title, "PathName", Command,
                   "StartMode", "Manual", "StartName", "LocalSystem");
        using (var com = Registry.LocalMachine.CreateSubKey(Com + @"\InprocServer32"))
        {
            com.SetValue("", Root + "LabView.dll");
            com.SetValue("ThreadingModel", "Apartment");
        }
        using (var cp = Registry.LocalMachine.CreateSubKey(Provider)) cp.SetValue("", Title);
        Mark("installed");
    }

    static void Stop()
    {
        using (var service = new ServiceController(Service))
        {
            if (service.Status != ServiceControllerStatus.Stopped)
            {
                if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
            }
        }
    }

    static void Disarm()
    {
        File.Delete(Root + "armed");
        using (var svc = Find("Win32_Service", Service))
        {
            if (svc == null) return;
            Require((string)svc["PathName"] == Command, "Unexpected service path. Stopped setup.");
            Stop();
            Invoke(svc, "ChangeStartMode", "StartMode", "Manual");
        }
    }

    static void Forget()
    {
#if OWNER_TRIAL
        if (UsesProgramData() && Directory.Exists(LabVault.Folder))
        {
            LabVault.PrepareForRemoval();
            File.Delete(LabVault.Store + ".new");
            File.Delete(LabVault.Store);
        }
#endif
        if (Directory.Exists(Root + "Store"))
        {
            Require((File.GetAttributes(Root + "Store") & FileAttributes.ReparsePoint) == 0,
                    "The original password folder is redirected.");
            File.Delete(Root + @"Store\seat.bin.new");
            File.Delete(Root + @"Store\seat.bin");
        }
        File.Delete(Root + "scope.bin");
        File.Delete(Root + "rejected");
    }

#if OWNER_TRIAL
    static bool UsesProgramData() { return File.ReadAllText(Root + "owner") == Owner; }

    static void CheckDataPathFree()
    {
        Require(!File.Exists(LabVault.Folder) && !Directory.Exists(LabVault.Folder),
                "The Always Locked Autologin folder in ProgramData is already in use. Nothing changed.");
    }

    internal static bool HasPassword()
    {
        return UsesProgramData() ? File.Exists(LabVault.Store) : Marked(@"Store\seat.bin");
    }

    // Replace the owner marker first so even interrupted upgrades can
    // remove both locations. A rename keeps the SYSTEM-only file ACL.
    static void UpgradeStore(bool keep)
    {
        string old = Root + @"Store\seat.bin";
        Require((File.GetAttributes(Root + "Store") & FileAttributes.ReparsePoint) == 0 &&
                (!File.Exists(old) || (File.GetAttributes(old) & FileAttributes.ReparsePoint) == 0),
                "The original password path changed. Uninstall before continuing.");
        Mark("owner.new");
        LabVault.CreateFolder();
        try { File.Replace(Root + "owner.new", Root + "owner", null); }
        catch { Directory.Delete(LabVault.Folder); throw; }
        if (keep)
        {
            // Only SYSTEM has access to the original file. Never grant the
            // manager read permission, even temporarily.
            using (var service = new ServiceController(Service))
            {
                service.Start(new[] { "move-store" });
                service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
            }
            Stop();
            Require(!File.Exists(old) && File.Exists(LabVault.Store), "Could not move the saved password.");
        }
        else File.Delete(old);
        File.Delete(old + ".new");
        Directory.Delete(Root + "Store");
    }

    internal static void MoveStore()
    {
        CheckIdentity(true);
        string old = Root + @"Store\seat.bin";
        Require(!Recovery.SafeMode && Installed() && UsesProgramData() && Marked("installed") &&
                !Marked("armed") && SignInMode() == 0 &&
                (File.GetAttributes(Root + "Store") & FileAttributes.ReparsePoint) == 0 &&
                (File.GetAttributes(old) & FileAttributes.ReparsePoint) == 0,
                "Unexpected password location or installation state.");
        LabVault.CheckFolder(LabVault.Folder);
        Require(MoveFileEx(old, LabVault.Store, 0), "Could not move the saved password.");
    }

    [DllImport("advapi32.dll")]
    static extern int RegFlushKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle key);

    // The SCM writes to SYSTEM in another process. Flushing our trial key
    // in SOFTWARE does not persist the service across an immediate reset.
    static void PersistService()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Service))
            Require(key != null && Object.Equals(key.GetValue("Start"), 2) && RegFlushKey(key.Handle) == 0,
                    "Windows could not save the automatic service registration.");
    }

    internal static int RestartEvent()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(Lab))
            return key == null ? 0 : (key.GetValue("ArsoEvent") as int? ?? 0);
    }

    internal static bool LegacyTrial()
    {
        string version = File.ReadAllText(Root + "owner");
        return version == OldOwner || version == "One-boot owner trial 2";
    }

    static bool ModuleMatches(string name, Stream source)
    {
        string target = Root + name;
        // Versions before the native backup had no separate notice.
        if (name == "Notice.exe" && !File.Exists(target)) return false;
        Require((File.GetAttributes(target) & FileAttributes.ReparsePoint) == 0,
                "The installation path changed. Uninstall before continuing.");
        using (var hash = SHA256.Create())
        using (var file = File.OpenRead(target))
            return Convert.ToBase64String(hash.ComputeHash(file)) ==
                   Convert.ToBase64String(hash.ComputeHash(source));
    }

    // Compare the files in the EXE the user opened. No network or version ordering.
    internal static bool NeedsUpdate()
    {
        if (!UsesProgramData()) return true;
        foreach (string name in Modules)
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                if (!ModuleMatches(name, source) || File.Exists(Root + name + ".new")) return true;
        return false;
    }

    // Upgrade the service and provider together while disarmed.
    static void RefreshModule(string name)
    {
        string target = Root + name;
        using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            bool matches = ModuleMatches(name, source);
            string staged = target + ".new";
            File.Delete(staged);
            if (matches) return;
            source.Position = 0;
            try
            {
                using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
                {
                    source.CopyTo(file);
                    file.Flush(true);
                }
                if (name == "Notice.exe" && !File.Exists(target))
                {
                    File.Move(staged, target);
                    return;
                }
                // The desktop notice can still be running.
                // Keep the old image under a unique name until Windows lets it go.
                string retired = RetiredName();
                try { File.Replace(staged, target, retired); }
                catch
                {
                    if (!File.Exists(target) && File.Exists(retired)) File.Move(retired, target);
                    throw;
                }
                DeleteModule(retired);
            }
            finally { File.Delete(staged); }
        }
    }

    internal static bool CanKeepPassword()
    {
        UpdateMode policy;
        return SignInMode() == 0 && Marked("armed") && HasPassword() &&
               !Marked("paused") && !Marked("rejected") && Compatibility.Evaluate(out policy) == Decision.Allow;
    }

    // A native sign-in skips the provider entirely. Consume this trial on
    // the first new boot even if Windows signs in before the service starts.
    internal static void CheckRestart(long boot, bool occupied)
    {
        using (var key = Registry.LocalMachine.OpenSubKey(Lab, true))
        {
            if (key == null) return;
            var mode = key.GetValue("SignInMode") as int?;
            if (mode == 0)
            {
                RestartSignOn.BeginBoot(key, boot, occupied);
                return;
            }
            if (mode != 1 || Compatibility.ScheduledHere(key)) return;
            int change = RestartSignOn.Change(key);
            if (!occupied && change == 0) return;
            EndTrial(key, change);
        }
    }

    internal static void ExpirePausedTrial()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(Lab, true))
        {
            if (key == null) return;
            var mode = key.GetValue("SignInMode") as int?;
            if (mode == 1) EndTrial(key, RestartSignOn.Change(key));
            // EndTrial commits the spent state before deleting the password.
            // A previous deletion may have failed. Never rearm the trial.
            else if (mode == 2) Forget();
        }
    }

    static void EndTrial(RegistryKey key, int change)
    {
        key.SetValue("SignInMode", 2);
        key.SetValue("ArsoEvent", change);
        key.Flush();
        File.Delete(Root + "armed");
        Forget();
    }
#endif

    internal static void Enable(GuestAccount account, SecureString password, UpdateMode mode, bool once)
    {
        CheckGuest();
        Require(!Recovery.SafeMode, "Only uninstall is available in Safe Mode.");
        var current = Compatibility.Current();
        Require(current != null && Enum.IsDefined(typeof(UpdateMode), mode),
                "Cannot verify the Windows version or update setting. Use manual sign-in.");
        bool fresh = !Installed();
#if OWNER_TRIAL
        OwnerTrial.RequireTarget(account, !fresh);
        LockPolicy.RequireLockAllowed(account.Sid);
        if (fresh) CheckConflicts(account);
        else if (!UsesProgramData()) CheckDataPathFree();
        else LabVault.CheckFolder(LabVault.Folder);
        bool keep = password == null;
        if (keep)
            Require(!fresh && !once && CanKeepPassword(), "Enter the Windows password to enable automatic sign-in.");
        else Verify(account, password);
        OwnerTrial.RequireTarget(account, !fresh);
        LockPolicy.RequireLockAllowed(account.Sid);
        bool enableArso = fresh || SignInMode() < 0;
#else
        Verify(account, password);
#endif
        if (!fresh)
            Require(Complete() && AccountSid() == account.Sid,
                    "Installation changed. Uninstall before setting up again.");
        try
        {
            if (fresh) Install(account);
            Disarm();
#if OWNER_TRIAL
            if (!fresh)
            {
                RefreshModule("Watch.exe");
                RefreshModule("Helper.exe");
                RefreshModule("LabView.dll");
                if (!UsesProgramData()) UpgradeStore(keep);
                RefreshModule("Notice.exe");
                RefreshModule("Entry.exe");
            }
#endif
            using (var lab = Registry.LocalMachine.OpenSubKey(Lab, true))
            {
#if OWNER_TRIAL
                lab.SetValue("EntryHash", EntryHash());
                // Verify the password first. Record ownership before changing
                // the computer-wide log so rollback can undo a partial setup.
                if (!RestartSignOn.HistoryEnabled())
                {
                    Mark(RestoreLog);
                    RestartSignOn.SetHistoryEnabled(true);
                }
                if (once) lab.SetValue("ArsoCheckpoint", RestartSignOn.Checkpoint());
                else RestartSignOn.Initialise(lab);
                lab.DeleteValue("ArsoEvent", false);
#else
                if (fresh) lab.SetValue("EntryHash", EntryHash());
#endif
                if (once)
                {
                    long boot = Compatibility.LastBoot();
                    lab.SetValue("TrialBoot", boot, RegistryValueKind.QWord);
#if OWNER_TRIAL
                    lab.SetValue("TrialBootUtc", Compatibility.BootTime(boot), RegistryValueKind.QWord);
#endif
                }
                else
                {
                    lab.DeleteValue("TrialBoot", false);
                    lab.DeleteValue("TrialBootUtc", false);
                }
                // 0 recurring, 1 pending trial, 2 spent.
                lab.SetValue("SignInMode", once ? 1 : 0);
                using (lab.CreateSubKey("used.once", RegistryKeyPermissionCheck.ReadWriteSubTree,
                                        RegistryOptions.Volatile)) {}
                lab.Flush();
            }
            Compatibility.Save(current, mode);
            File.Delete(Root + "paused");
            File.Delete(LabVault.Store + ".new");
            if (password != null)
            {
                LabVault.Enrol(password);
                Stop();
            }
            using (var svc = Find("Win32_Service", Service))
                Invoke(svc, "ChangeStartMode", "StartMode", "Automatic");
            using (var service = new ServiceController(Service))
            {
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
            }
#if OWNER_TRIAL
            PersistService();
            // A change during installation must follow the rollback path.
            LockPolicy.RequireLockAllowed(account.Sid);
#endif
            File.Delete(Root + "rejected");
            Mark("armed");
#if OWNER_TRIAL
            // Last setup action. Password rejection and earlier failures
            // must leave the account's Windows preference unchanged.
            if (enableArso) RestartSignOn.SetEnabled(account.Sid, true);
#endif
        }
        catch (Exception error)
        {
            if (fresh && Installed())
            {
                Remove(false, true);
                throw new InvalidOperationException("Setup failed and was rolled back. " + error.Message, error);
            }
            if (!fresh)
            {
                Disable();
                throw new InvalidOperationException("Changes failed. Automatic sign-in is disabled. " + error.Message, error);
            }
            throw;
        }
    }

    internal static void Disable()
    {
        CheckGuest();
        Require(!Recovery.SafeMode, "Only uninstall is available in Safe Mode.");
        Require(Installed() && Marked("installed"), "No complete installation.");
#if OWNER_TRIAL
        OwnerTrial.RequireTarget(OwnerTrial.Current(), true);
#endif
        Disarm();
        Forget();
        using (var lab = Registry.LocalMachine.OpenSubKey(Lab, true))
        {
            lab.DeleteValue("TrialBoot", false);
            lab.DeleteValue("TrialBootUtc", false);
            lab.DeleteValue("SignInMode", false);
            lab.Flush();
        }
        File.Delete(Root + "paused");
#if OWNER_TRIAL
        RestartSignOn.SetEnabled(AccountSid(), false);
#endif
    }

    static string RecoverySid()
    {
        return Marked("recovery.sid") ? File.ReadAllText(Root + "recovery.sid", Encoding.Unicode) : AccountSid();
    }

    static string Restore(bool service)
    {
#if OWNER_TRIAL
        // A later installation can take over one of our paths. Do not remove
        // someone else's provider or follow a replaced script directory.
        using (var provider = Registry.LocalMachine.OpenSubKey(Provider))
        using (var com = Registry.LocalMachine.OpenSubKey(Com + @"\InprocServer32"))
            Require((provider == null || Object.Equals(provider.GetValue(""), Title)) &&
                    (com == null || Object.Equals(com.GetValue(""), Root + "LabView.dll")),
                    "The registered sign-in provider changed. Removal stopped.");
        foreach (string folder in Folders)
            Require(!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0,
                    "The logon script directory changed. Removal stopped.");
#endif
        if (Recovery.SafeMode)
            Recovery.DeleteStoppedService(Service, Command);
        else if (!service)
            Disarm();
        Forget();
        Registry.LocalMachine.DeleteSubKeyTree(Provider, false);
        Registry.LocalMachine.DeleteSubKeyTree(Com, false);
        string sid = RecoverySid();
        string user = Recovery.ResolveLocalUser(sid);
        if (user != null && ReadScript(user) == Script) SetScript(user, "");
        // Only older installations created a share. Never remove a later,
        // unrelated share from a manager that installed local scripts only.
        bool legacy = File.ReadAllText(Root + "owner") == Legacy;
        if (Recovery.SafeMode && legacy) Recovery.RemoveShare(Folders[3]);
        if (!Recovery.SafeMode)
        {
            using (var svc = Find("Win32_Service", Service))
                if (svc != null)
                {
                    Require((string)svc["PathName"] == Command, "Unexpected service path.");
                    Invoke(svc, "Delete");
                }
            if (legacy)
                using (var share = Find("Win32_Share", "NETLOGON"))
                    if (share != null && (string)share["Path"] == Folders[3]) Invoke(share, "Delete");
        }
        for (int i = Folders.Length - 1; i >= 0; --i)
        {
            if (!Marked("folder" + i) || !Directory.Exists(Folders[i])) continue;
            string file = Path.Combine(Folders[i], Script);
            if (i >= 3 && File.Exists(file) && File.ReadAllText(file) == Body) File.Delete(file);
            if (Directory.GetFileSystemEntries(Folders[i]).Length == 0) Directory.Delete(Folders[i]);
        }
        using (var policy = Registry.LocalMachine.OpenSubKey(SystemPolicy, true))
            foreach (string key in UndoPolicies)
            {
                if (!Object.Equals(policy.GetValue(key), 1)) continue;
                string prior = File.ReadAllText(Root + key);
                if (prior.Length == 0) policy.DeleteValue(key);
                else policy.SetValue(key, Int32.Parse(prior), RegistryValueKind.DWord);
            }
        Registry.LocalMachine.DeleteSubKeyTree(Lab, false);
        File.Delete(Root + "journal");
        return sid;
    }

    internal static void Remove() { Remove(false); }

    internal sealed class RemovedWithWarning : InvalidOperationException
    {
        internal RemovedWithWarning(string message) : base(message) {}
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string from, string to, int flags);

    // An in-use service image or provider can stay mapped until sign-out.
    // Queue only its unique, retired name so reinstalling is safe.
    static string RetiredName()
    {
        return Path.Combine(Path.GetDirectoryName(Root.TrimEnd('\\')),
                            "ArsoLab-" + Guid.NewGuid().ToString("N") + ".old");
    }

    static void DeleteModule(string file)
    {
        try { File.Delete(file); return; }
        catch (IOException) {}
        catch (UnauthorizedAccessException) {}
        string retired = RetiredName();
        File.Move(file, retired);
        if (!MoveFileEx(retired, null, 4))
        {
            File.Move(retired, file);
            throw new IOException("Restart and retry removal.");
        }
    }

    internal static void Remove(bool service, bool rollback = false)
    {
        CheckIdentity(service);
        Require(Installed(), "No managed installation.");
        UpdateMode mode;
        if (service)
            Require(!Recovery.SafeMode && Marked("installed") && Marked("paused") && Marked("journal") &&
                    Compatibility.Evaluate(out mode) == Decision.Remove, "No automatic uninstall requested.");
        File.Delete(Root + "armed");
        File.Delete(Root + "installed");
        string sid = Marked("journal") ? Restore(service) : null;
#if OWNER_TRIAL
        // Previous releases could finish Restore before the data folder was
        // removed. An explicit retry still targets the original account.
        if (!rollback && sid == null && (Marked("recovery.sid") || Marked("TestSid")))
            sid = RecoverySid();
        if (UsesProgramData() && Directory.Exists(LabVault.Folder))
        {
            LabVault.PrepareForRemoval();
            Directory.Delete(LabVault.Folder);
        }
        File.Delete(Root + "owner.new");
        // Failure to change a Windows preference must never block removal.
        bool preferenceFailed = !rollback && sid == null, logFailed = false;
        if (!rollback && sid != null)
        {
            try { RestartSignOn.SetEnabled(sid, false); }
            catch (Exception) { preferenceFailed = true; }
        }
        if (Marked(RestoreLog))
        {
            try { RestartSignOn.SetHistoryEnabled(false); }
            catch (Exception) { logFailed = true; }
            if (!logFailed) File.Delete(Root + RestoreLog);
        }
#endif
        foreach (string name in Modules) DeleteModule(Root + name);
#if OWNER_TRIAL
        foreach (string name in Modules) File.Delete(Root + name + ".new");
#endif
        foreach (string name in UndoPolicies) File.Delete(Root + name);
        for (int i = 0; i < Folders.Length; ++i) File.Delete(Root + "folder" + i);
        foreach (string name in new[] { "case.1", "provider.log", "trace.log", "paused" })
            File.Delete(Root + name);
        if (Directory.Exists(Root + "Store")) Directory.Delete(Root + "Store");
        // Retain the recovery identity through any failure above, including
        // an unrelated file that stops removal of our directory.
        foreach (string path in Directory.GetFileSystemEntries(Root))
        {
#if OWNER_TRIAL
            if (logFailed && Path.GetFileName(path) == RestoreLog) continue;
#endif
            string name = Path.GetFileName(path);
            Require(name == "owner" || name == "TestSid" || name == "recovery.sid",
                    "Unrecognized files remain in the installation folder.");
        }
        File.Delete(Root + "TestSid");
        File.Delete(Root + "recovery.sid");
#if OWNER_TRIAL
        if (logFailed) File.Delete(Root + RestoreLog);
#endif
        File.Delete(Root + "owner");
        Directory.Delete(Root);
#if OWNER_TRIAL
        if (logFailed)
            throw new RemovedWithWarning(preferenceFailed
                ? "Removed. Check restart sign-in and the LSA Operational log. Windows could not restore both settings."
                : "Removed. Windows could not turn the LSA Operational log back off. Check Event Viewer.");
        if (preferenceFailed)
            throw new RemovedWithWarning("Uninstalled. Turn off restart sign-in in Windows Settings for the original account.");
#endif
    }
}
