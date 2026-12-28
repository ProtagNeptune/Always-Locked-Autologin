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
    static readonly string Store = Bench.Root + @"Store\seat.bin";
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
