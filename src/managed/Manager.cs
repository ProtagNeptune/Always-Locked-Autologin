using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;

internal sealed class Manager : Form
{
    readonly Color ink = Color.FromArgb(25, 39, 61);
    readonly Color blue = Color.FromArgb(12, 87, 181);
    readonly Color warning = Color.FromArgb(140, 62, 16);
    readonly Label state = new Label(), help = new Label(), feedback = new Label(), field = new Label();
    readonly ComboBox accounts = new ComboBox();
    readonly ComboBox updates = new ComboBox();
    readonly TextBox password = new TextBox();
    readonly Button primary = new Button(), secondary = new Button(), uninstall = new Button();
    bool busy, confirming, installed, canTest;

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        using (var mutex = new Mutex(true, @"Global\HomeLab.AutologinManager", out first))
        {
            try
            {
                if (!first) throw new InvalidOperationException("The manager is already open.");
                GuestSetup.CheckGuest();
                Application.Run(new Manager());
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message, GuestSetup.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    void Place(Control c, string id, int x, int y, int w, int h, string text)
    {
        c.Name = id;
        c.SetBounds(x, y, w, h);
        c.Text = text;
        Controls.Add(c);
    }

    internal Manager()
    {
        GuestSetup.CheckGuest();
        Text = GuestSetup.Title;
        Font = new Font("Segoe UI", 10);
        ForeColor = ink;
        BackColor = Color.White;
        ClientSize = new Size(552, 548);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Place(new Label { ForeColor = blue, Font = new Font(Font, FontStyle.Bold) },
              "lab", 26, 20, 500, 24, "QEMU TEST   /   Windows 11 Home");
        Place(state, "status", 23, 48, 510, 40, "");
        state.Font = new Font(Font.FontFamily, 17, FontStyle.Bold);
        Place(help, "help", 26, 95, 500, 51, "");
        Place(new Label(), "accountLabel", 26, 152, 500, 23, "&Local account");
        accounts.DropDownStyle = ComboBoxStyle.DropDownList;
        Place(accounts, "account", 28, 177, 496, 29, "");
        Place(field, "field", 26, 221, 500, 24, "&Windows password  (use a test password, never a PIN)");
        password.UseSystemPasswordChar = true;
        password.MaxLength = LabVault.Limit + 1;
        Place(password, "password", 28, 248, 496, 29, "");
        Place(new Label(), "updateLabel", 26, 285, 500, 24, "After a Windows &update");
        updates.DropDownStyle = ComboBoxStyle.DropDownList;
        updates.Items.AddRange(new[] { "Disable on any version change (recommended)",
            "Disable on major build changes", "Continue automatically", "Uninstall on version change" });
        Place(updates, "updates", 28, 311, 496, 29, "");
        Place(feedback, "feedback", 26, 353, 500, 48, "");
        Place(new Label { BackColor = Color.FromArgb(255, 245, 220), ForeColor = warning,
                          Padding = new Padding(10, 6, 8, 4) },
              "risk", 28, 412, 496, 56, "Windows signs in before it locks. The desktop can be visible and input can resume during that gap.");
        Place(uninstall, "remove", 28, 486, 114, 39, "Uninstall");
        Place(secondary, "secondary", 177, 486, 150, 39, "");
        Place(primary, "primary", 336, 486, 188, 39, "");
        foreach (var b in new[] { primary, secondary, uninstall })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(181, 194, 212);
            b.Cursor = Cursors.Hand;
        }
        primary.ForeColor = Color.White;
        uninstall.ForeColor = warning;
        primary.Click += delegate { Submit(false); };
        secondary.Click += delegate {
            if (confirming) RefreshState();
            else if (canTest) Submit(true);
            else Run("Disabling automatic sign-in...", GuestSetup.Disable);
        };
        uninstall.Click += delegate { Confirm(); };
        accounts.SelectedIndexChanged += delegate { password.Clear(); };
        updates.SelectedIndexChanged += delegate {
            feedback.ForeColor = warning;
            feedback.Text = updates.SelectedIndex == (int)UpdateMode.Uninstall ?
                "Any version change will remove the app and saved password without asking." :
                "Enter the account password and use the blue button to save this choice.";
        };
        FormClosing += (s, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        RefreshState();
    }

    void RefreshState()
    {
        confirming = false;
        password.Clear();
        feedback.Text = "";
        installed = GuestSetup.Installed();
        if (Recovery.SafeMode)
        {
            Controls["lab"].Text = "QEMU TEST   /   Windows 11 Home   /   Safe Mode";
            Controls["accountLabel"].Visible = accounts.Visible = field.Visible = password.Visible = false;
            Controls["updateLabel"].Visible = updates.Visible = false;
            primary.Visible = secondary.Visible = false;
            uninstall.Visible = installed;
            state.Text = installed ? "Remove automatic sign-in" : "No installation found";
            state.ForeColor = ink;
            help.Text = installed ? "Safe Mode allows removal only. You can uninstall without entering a password."
                                  : "Automatic sign-in is not installed. Restart Windows normally to set it up.";
            Controls["risk"].Text = "Safe Mode skips automatic sign-in. Your account, files and Startup entries stay on this computer.";
            AcceptButton = null;
            return;
        }
        bool complete = installed && GuestSetup.Complete();
        UpdateMode mode = UpdateMode.PauseAny;
        var decision = complete ? Compatibility.Evaluate(out mode) : Decision.Unknown;
        updates.SelectedIndex = (int)mode;
        feedback.Text = "";
        bool paused = complete && (GuestSetup.Marked("paused") ||
                      (GuestSetup.Marked("armed") && decision != Decision.Allow));
        int launch = complete ? GuestSetup.SignInMode() : -1;
        bool active = complete && !paused && GuestSetup.Marked("armed") && (launch == 0 || launch == 1);
        bool rejected = complete && GuestSetup.Marked("rejected");
        accounts.Items.Clear();
        foreach (var account in GuestSetup.Accounts())
            if (!installed || (complete && account.Sid == GuestSetup.AccountSid()))
                accounts.Items.Add(account);
        if (accounts.Items.Count != 0) accounts.SelectedIndex = 0;
        accounts.Enabled = !installed;
        primary.BackColor = blue;
        primary.Enabled = accounts.SelectedIndex >= 0;
        uninstall.Visible = installed;
        canTest = primary.Enabled && !active && !rejected && !paused && !GuestSetup.Marked(@"Store\seat.bin");
        secondary.Visible = canTest || active || rejected || (complete && GuestSetup.Marked(@"Store\seat.bin"));
        secondary.Text = canTest ? "Test on next boot" : "Disable";
        password.Visible = field.Visible = primary.Enabled;
        Controls["updateLabel"].Visible = updates.Visible = primary.Enabled;
        primary.Text = !installed ? "Install and enable" : active && launch == 1 ? "Enable every boot" :
                       active ? "Save changes" :
                       rejected ? "Update and enable" : paused ? "Re-enable" : "Enable";
        AcceptButton = canTest ? secondary : primary;
        state.ForeColor = ink;
        if (!primary.Enabled)
        {
            state.Text = installed ? "Removal needed" : "No local test account";
            help.Text = installed ? "Setup is incomplete or the account is unavailable. Uninstall to restore the previous settings."
                                  : "Create a separate local test account in the guest and reopen the manager. LabUser stays available for recovery.";
        }
        else if (!installed)
        {
            state.Text = "Set up automatic sign-in";
            help.Text = "Test one boot or enable every boot. Both options install the service and request a lock after sign-in.";
        }
        else if (active && launch == 1)
        {
            state.Text = "One-boot trial ready";
            help.Text = "The next boot gets one attempt. Later boots require manual sign-in. Disable cancels the trial.";
            AcceptButton = null;
        }
        else if (!active && !paused && launch == 2)
        {
            state.Text = "Trial ended";
            help.Text = canTest ? "Windows now waits for manual sign-in. Test again, enable every boot or uninstall."
                                : "Automatic sign-in is off. Choose Disable to remove the remaining saved password, or uninstall.";
        }
        else if (paused)
        {
            state.Text = "Paused after Windows update";
            state.ForeColor = warning;
            help.Text = (decision == Decision.Unknown ? "Version or settings unavailable." : "Windows version changed.") +
                        " Check compatibility before re-enabling, or uninstall.";
        }
        else if (active)
        {
            bool running;
            using (var svc = new ServiceController("BenchWatch"))
                running = svc.Status == ServiceControllerStatus.Running;
            state.Text = running ? "Enabled" : "Service stopped";
            state.ForeColor = running ? Color.FromArgb(15, 113, 75) : warning;
            help.Text = running ? "Windows signs in once per boot. Enter the current password to save your password or update preference."
                                : "Automatic sign-in needs the service. Enter the current password to restart it or disable automatic sign-in.";
        }
        else if (rejected)
        {
            state.Text = "Paused";
            state.ForeColor = warning;
            help.Text = "Windows rejected the saved password. Sign in manually until you update it. The next boot will skip automatic sign-in.";
        }
        else
        {
            state.Text = "Disabled";
            help.Text = "Windows will wait for manual sign-in. Enter the current account password to enable automatic sign-in again.";
        }
    }

    void Confirm()
    {
        confirming = true;
        password.Clear();
        password.Visible = field.Visible = uninstall.Visible = false;
        Controls["updateLabel"].Visible = updates.Visible = false;
        state.Text = "Remove Always Locked Autologin?";
        state.ForeColor = warning;
        help.Text = "Remove the saved password, service and sign-in components. Restore the settings changed during setup.";
        feedback.ForeColor = ink;
        feedback.Text = "Keep the local account, its files and all Startup apps and shortcuts.";
        secondary.Text = "Cancel";
        secondary.Visible = primary.Visible = primary.Enabled = true;
        primary.Text = "Confirm removal";
        primary.BackColor = warning;
        AcceptButton = secondary;
        secondary.Focus();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hwnd, IntPtr text, int length);

    SecureString TakePassword()
    {
        int length = password.TextLength;
        if (length < 1 || length > LabVault.Limit) return null;
        IntPtr buffer = Marshal.AllocHGlobal((length + 1) * 2);
        try
        {
            if (GetWindowText(password.Handle, buffer, length + 1) != length) return null;
            var secret = new SecureString();
            for (int i = 0; i < length; ++i) secret.AppendChar((char)Marshal.ReadInt16(buffer, i * 2));
            secret.MakeReadOnly();
            return secret;
        }
        finally
        {
            for (int i = 0; i <= length; ++i) Marshal.WriteInt16(buffer, i * 2, 0);
            Marshal.FreeHGlobal(buffer);
            password.Clear();
            password.ClearUndo();
        }
    }

    void Submit(bool once)
    {
        if (confirming) { Run("Restoring guest settings...", GuestSetup.Remove); return; }
        if (Recovery.SafeMode) return;
        var account = (GuestAccount)accounts.SelectedItem;
        var mode = (UpdateMode)updates.SelectedIndex;
        var secret = TakePassword();
        if (secret == null)
        {
            password.Clear();
            feedback.ForeColor = warning;
            feedback.Text = "Enter a Windows password of 1 to 256 characters.";
            return;
        }
        Run("Checking the password and configuring the service...", delegate {
            using (secret) GuestSetup.Enable(account, secret, mode, once);
        });
    }

    void Run(string progress, Action action)
    {
        busy = true;
        Enabled = false;
        feedback.Text = progress;
        feedback.ForeColor = blue;
        bool removing = confirming;
        ThreadPool.QueueUserWorkItem(delegate {
            string error = null;
            try { action(); }
            catch (Exception e) { error = e.Message; }
            BeginInvoke((Action)delegate {
                busy = false;
                Enabled = true;
                try { RefreshState(); }
                catch (Exception e) { MessageBox.Show(e.Message, Text); Close(); return; }
                feedback.ForeColor = error == null ? blue : warning;
                feedback.Text = error ?? (removing ? "Uninstalled. Windows will wait for manual sign-in." :
                    GuestSetup.Marked("armed") ? "Password verified and saved. Ready for the next boot." :
                    "Saved password removed. The service remains installed.");
            });
        });
    }
}
