// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;

// Enrolment through the service. Only LocalSystem protects the password.
public static class LabVault
{
    const string PipePrefix = "HomeLab.Seal.";
#if OWNER_TRIAL
    internal static string Folder
    {
        get
        {
            string parent = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (String.IsNullOrEmpty(parent) || !Path.IsPathRooted(parent) || parent.StartsWith(@"\\") ||
                (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Cannot locate a local ProgramData folder.");
            string path = Path.Combine(parent, GuestSetup.Title);
            if (path.Length + @"\seat.bin.new".Length >= 260)
                throw new IOException("The ProgramData path is too long.");
            return path;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SecurityAttributes
    {
        internal int Size;
        internal IntPtr Descriptor;
        internal int Inherit;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool CreateDirectoryW(string path, ref SecurityAttributes attributes);

    // Ordinary users can create names under ProgramData. Create exclusively
    // with the final ACL in one operation. Never adopt an existing directory.
    internal static void CreateFolder()
    {
        var acl = new DirectorySecurity();
        acl.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)");
        var bytes = GCHandle.Alloc(acl.GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes {
                Size = Marshal.SizeOf(typeof(SecurityAttributes)), Descriptor = bytes.AddrOfPinnedObject()
            };
            if (!CreateDirectoryW(Folder, ref attributes))
                throw new IOException("Cannot create the private ProgramData folder. Check for an existing folder or file.");
        }
        finally { bytes.Free(); }
    }

    // Explorer can add an access rule when an administrator opens the folder.
    // Restore the original restricted ACL before removing the two known files.
    internal static void PrepareForRemoval()
    {
        string folder = Folder;
        var acl = OwnedFolder(folder);
        if (!Private(acl))
        {
            acl.SetSecurityDescriptorSddlForm("D:P(A;;FA;;;SY)(A;;FA;;;BA)", AccessControlSections.Access);
            Directory.SetAccessControl(folder, acl);
            CheckFolder(folder);
        }
    }

    static readonly SecurityIdentifier Administrators =
        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

    static DirectorySecurity OwnedFolder(string folder)
    {
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The password folder is redirected.");
        var acl = Directory.GetAccessControl(folder);
        if (!Administrators.Equals(acl.GetOwner(typeof(SecurityIdentifier))))
            throw new IOException("The password folder permissions changed.");
        return acl;
    }

    static bool Private(DirectorySecurity acl)
    {
        if (!acl.AreAccessRulesProtected) return false;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (!SystemSid.Equals(rule.IdentityReference) && !Administrators.Equals(rule.IdentityReference))
                return false;
        return true;
    }

    internal static void CheckFolder(string folder)
    {
        if (!Private(OwnedFolder(folder)))
            throw new IOException("Unexpected access to the password folder.");
    }

    internal static string Store { get { return Path.Combine(Folder, "seat.bin"); } }
#else
    internal static readonly string Store = Bench.Root + @"Store\seat.bin";
#endif
    public const int Limit = 256;
    static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

    // Called by the elevated manager. The only service argument is a
    // fresh pipe identifier. Only a local SYSTEM process can connect.
    public static void Enrol(SecureString password)
    {
#if OWNER_TRIAL
        int mode = GuestSetup.SignInMode();
        if (OwnerTrial.Current().Sid != GuestSetup.AccountSid() || (mode != 0 && mode != 1) ||
            password.Length < 1 || password.Length > Limit || File.Exists(Bench.Root + "armed"))
            throw new InvalidOperationException("The account or installation changed.");
#else
        if (!String.Equals(Environment.MachineName, "HomeLab", StringComparison.OrdinalIgnoreCase) ||
            Environment.UserName != "LabUser" || password.Length < 1 || password.Length > Limit ||
            File.Exists(Bench.Root + "armed"))
            throw new InvalidOperationException("Invalid guest setup");
#endif
        var id = Guid.NewGuid().ToString("N");
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                                             PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(SystemSid, PipeAccessRights.FullControl, AccessControlType.Allow));
        using (var pipe = new NamedPipeServerStream(PipePrefix + id, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 128, 128, acl))
        using (var svc = new ServiceController("BenchWatch"))
        {
            var connect = pipe.BeginWaitForConnection(null, null);
            svc.Start(new[] { id });
            if (!connect.AsyncWaitHandle.WaitOne(30000))
                throw new System.TimeoutException("The password service did not start.");
            pipe.EndWaitForConnection(connect);
            var bytes = new byte[password.Length * 2];
            IntPtr copy = Marshal.SecureStringToGlobalAllocUnicode(password);
            try
            {
                Marshal.Copy(copy, bytes, 0, bytes.Length);
                pipe.WriteByte((byte)bytes.Length);
                pipe.WriteByte((byte)(bytes.Length >> 8));
                pipe.Write(bytes, 0, bytes.Length);
            }
            finally
            {
                Array.Clear(bytes, 0, bytes.Length);
                Marshal.ZeroFreeGlobalAllocUnicode(copy);
            }
            byte[] reply = new byte[1];
            var read = pipe.BeginRead(reply, 0, 1, null, null);
            if (!read.AsyncWaitHandle.WaitOne(30000) || pipe.EndRead(read) != 1 || reply[0] != 1)
                throw new IOException("The service did not confirm password storage.");
        }
    }

    // Executed as LocalSystem with automatic sign-in disarmed.
    internal static void Seal(string id)
    {
        Guid token;
        if (!Guid.TryParseExact(id, "N", out token) || !WindowsIdentity.GetCurrent().IsSystem ||
            Bench.Trial() != 1 || File.Exists(Bench.Root + "armed"))
            return;
        using (var pipe = new NamedPipeClientStream(".", PipePrefix + id, PipeDirection.InOut,
                                                     PipeOptions.None, TokenImpersonationLevel.Identification))
        {
            pipe.Connect(10000);
            int low = pipe.ReadByte(), high = pipe.ReadByte();
            int length = low | (high << 8);
            if (length <= 0 || length > Limit * 2 || length % 2 != 0)
                throw new InvalidDataException();
#if OWNER_TRIAL
            CheckFolder(Folder);
#endif
            byte[] password = new byte[length], check = null;
            string staged = Store + ".new";
            try
            {
                int count = 0;
                while (count < password.Length)
                {
                    int got = pipe.Read(password, count, password.Length - count);
                    if (got == 0)
                        throw new EndOfStreamException();
                    count += got;
                }
                for (int i = 0; i < count; i += 2)
                    if (password[i] == 0 && password[i + 1] == 0)
                        throw new InvalidDataException();
                var sid = File.ReadAllBytes(Bench.Root + "TestSid");
                var blob = ProtectedData.Protect(password, sid, DataProtectionScope.CurrentUser);
                var acl = new FileSecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.SetOwner(SystemSid);
                acl.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl,
                                                          AccessControlType.Allow));
                using (var file = new FileStream(staged, FileMode.CreateNew, FileSystemRights.Write,
                            FileShare.None, 4096, FileOptions.WriteThrough, acl))
                    file.Write(blob, 0, blob.Length);
                check = ProtectedData.Unprotect(File.ReadAllBytes(staged), sid, DataProtectionScope.CurrentUser);
                if (check.Length != count)
                    throw new InvalidDataException();
                for (int i = 0; i < count; ++i)
                    if (password[i] != check[i])
                        throw new InvalidDataException();
#if !OWNER_TRIAL
                // A public, unrelated test value lets LabSeat check the DPAPI
                // boundary without ever receiving the protected credential.
                File.WriteAllBytes(Bench.Root + "scope.bin",
                    ProtectedData.Protect(new byte[] { 42 }, null, DataProtectionScope.CurrentUser));
                byte[] sample = ProtectedData.Unprotect(File.ReadAllBytes(Bench.Root + "scope.bin"),
                                                        null, DataProtectionScope.CurrentUser);
                if (sample.Length != 1 || sample[0] != 42)
                    throw new InvalidDataException();
#endif
                if (File.Exists(Store))
                    File.Replace(staged, Store, null);
                else
                    File.Move(staged, Store);
                pipe.WriteByte(1);
            }
            finally
            {
                Array.Clear(password, 0, password.Length);
                if (check != null)
                    Array.Clear(check, 0, check.Length);
                File.Delete(staged);
            }
        }
    }
}
