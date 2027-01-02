// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion(Manager.VersionNumber)]
[assembly: System.Reflection.AssemblyInformationalVersion(Manager.VersionNumber)]

internal sealed class Manager : Form
{
    internal const string VersionNumber = "0.2.2";

    readonly Color ink = Color.FromArgb(25, 39, 61);
    readonly Color blue = Color.FromArgb(12, 87, 181);
    readonly Color warning = Color.FromArgb(140, 62, 16);
    readonly Label state = new Label(), help = new Label(), feedback = new Label(), field = new Label();
    readonly ComboBox accounts = new ComboBox();
    readonly ComboBox updates = new ComboBox();
    readonly TextBox password = new TextBox();
    readonly Button primary = new Button(), secondary = new Button(), uninstall = new Button();
    bool busy, confirming, installed, canTest;
#if OWNER_TRIAL
    readonly Button disable = new Button();
    bool keepPassword, appUpdate;
#endif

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
        // The guest test harness also opens this form from PowerShell.
        // Use the manager's icon even when it is not the entry assembly.
        try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(Manager).Assembly.Location); }
        catch (Exception) { } // Icon loading must never prevent recovery.
        Font = new Font("Segoe UI", 10);
        ForeColor = ink;
        BackColor = Color.White;
        ClientSize = new Size(552, 548);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Place(new Label { ForeColor = blue, Font = new Font(Font, FontStyle.Bold) },
              "lab", 26, 20, 360, 24, "");
        Place(new Label { ForeColor = Color.FromArgb(78, 98, 124), TextAlign = ContentAlignment.TopRight,
                          AccessibleName = "App version " + ProductVersion },
              "version", 390, 20, 136, 24, "v" + ProductVersion);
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
        updates.Items.AddRange(new[] { "Pause on any version change (recommended)",
            "Pause on major build changes", "Continue automatically", "Uninstall on version change" });
        Place(updates, "updates", 28, 311, 496, 29, "");
        Place(feedback, "feedback", 26, 353, 500, 48, "");
        Place(new Label { BackColor = Color.FromArgb(255, 245, 220), ForeColor = warning,
                          Padding = new Padding(10, 6, 8, 4) },
              "risk", 28, 412, 496, 56, "Windows signs in before it locks. The desktop can be visible and input can resume during that gap.");
        Place(uninstall, "remove", 28, 486, 114, 39, "Uninstall");
        Place(secondary, "secondary", 177, 486, 150, 39, "");
        Place(primary, "primary", 336, 486, 188, 39, "");
#if OWNER_TRIAL
        uninstall.Width = 98;
        Place(disable, "disable", 133, 486, 81, 39, "Disable");
        disable.Visible = false;
        disable.Click += delegate {
            if (!Recovery.SafeMode && installed && !confirming)
                Run("Disabling automatic sign-in...", GuestSetup.Disable,
                    "Saved password removed. Windows restart sign-in is off. The app stays installed.");
        };
        foreach (var b in new[] { primary, secondary, uninstall, disable })
#else
        foreach (var b in new[] { primary, secondary, uninstall })
#endif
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
#if OWNER_TRIAL
            ShowUpdateChoice();
#else
            feedback.ForeColor = warning;
            feedback.Text = updates.SelectedIndex == (int)UpdateMode.Uninstall ?
                "Any version change will remove the app and saved password without asking." :
                "Enter the account password and use the blue button to save this choice.";
#endif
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
#if OWNER_TRIAL
        Controls["lab"].Text = "WINDOWS   /   Sign-in options";
        disable.Visible = keepPassword = appUpdate = false;
        canTest = false;
#else
        Controls["lab"].Text = "QEMU TEST   /   Windows 11 Home";
#endif
        if (Recovery.SafeMode)
        {
            if (!Controls["lab"].Text.EndsWith("Safe Mode")) Controls["lab"].Text += "   /   Safe Mode";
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
#if OWNER_TRIAL
        RefreshOwnerTrial();
#else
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
#endif
    }

#if OWNER_TRIAL
    void ShowUpdateChoice()
    {
        feedback.ForeColor = ink;
        switch ((UpdateMode)updates.SelectedIndex)
        {
            case UpdateMode.PauseBuild:
                feedback.Text = "Only a change before the dot pauses the app. A revision after the dot keeps automatic sign-in on.";
                break;
            case UpdateMode.Continue:
                feedback.ForeColor = warning;
                feedback.Text = "The app will keep trying after Windows updates, even on untested builds.";
                break;
            case UpdateMode.Uninstall:
                feedback.ForeColor = warning;
                feedback.Text = "Any build or revision change will remove the app and saved password without asking.";
                break;
            default:
                feedback.Text = "A change to the Windows build or revision pauses the app until you re-enable it.";
                break;
        }
    }

    // Always leave removal available, including for a different recovery
    // administrator, an earlier incompatible install or a damaged backup.
    void RefreshOwnerTrial()
    {
        AcceptButton = null;
        primary.Visible = secondary.Visible = false;
        uninstall.Visible = installed;
        Controls["updateLabel"].Visible = updates.Visible = false;
        Controls["accountLabel"].Visible = accounts.Visible = field.Visible = password.Visible = false;
        accounts.Items.Clear();
        accounts.Enabled = false;
        state.ForeColor = ink;
        UpdateMode policy = UpdateMode.PauseAny;
        bool active = false;
        bool canDisable = false;
        try
        {
            var user = OwnerTrial.Current();
            if (installed)
            {
                if (GuestSetup.LegacyTrial())
                {
                    state.Text = "Upgrade from an earlier trial";
                    state.ForeColor = warning;
                    help.Text = "Choose Uninstall first. Then open this EXE again, enter your Windows password and choose a sign-in mode.";
                    return;
                }
                if (!GuestSetup.Complete() || GuestSetup.AccountSid() != user.Sid)
                    throw new InvalidOperationException("Only a complete installation for the signed-in account can be edited. Uninstall is still available.");
                int launch = GuestSetup.SignInMode();
                var decision = Compatibility.Evaluate(out policy);
                bool armed = GuestSetup.Marked("armed");
                bool saved = GuestSetup.HasPassword();
                bool paused = GuestSetup.Marked("paused") || GuestSetup.Marked("rejected") ||
                              (armed && decision != Decision.Allow);
                bool pending = launch == 1 && armed && saved && !paused && Compatibility.ValidPendingTrial();
                bool running;
                using (var svc = new ServiceController("BenchWatch"))
                    running = svc.Status == ServiceControllerStatus.Running;
                active = running && GuestSetup.CanKeepPassword();
                appUpdate = active && GuestSetup.NeedsUpdate();
                if (appUpdate) Controls["lab"].Text = "WINDOWS   /   App update";
                if (active && !RestartSignOn.HistoryEnabled())
                {
                    state.Text = "Windows sign-in log is off";
                    state.ForeColor = warning;
                    help.Text = appUpdate
                        ? "Choose Update app to turn the log back on. Leave the password blank to keep your saved password."
                        : "The app cannot verify restart sign-in. Choose Save changes to turn the log back on and keep your saved password.";
                }
                else if (active)
                {
                    state.Text = "Enabled on every boot";
                    state.ForeColor = Color.FromArgb(15, 113, 75);
                    help.Text = appUpdate
                        ? "Choose Update app to install this copy. Leave the fields as they are to keep your password and settings. No uninstall needed."
                        : "Leave the password blank to save the update setting. Disable removes the saved password and turns off Windows restart sign-in.";
                }
                else if (pending && running)
                {
                    state.Text = "One-boot trial ready";
                    help.Text = "Windows handles prepared restarts. On other boots the app can try once. Disable cancels the trial.";
                }
                else if (launch == 2 && !paused)
                {
                    state.Text = "Trial ended";
                    int preparation = GuestSetup.RestartEvent();
                    help.Text = preparation == 320 ? "Windows prepared automatic sign-in (ARSO). The app skipped its password." :
                                preparation == 322 ? "Windows could not prepare automatic sign-in. The app left sign-in to Windows." :
                                preparation < 0 ? "The app could not verify Windows restart history. It skipped sign-in." :
                                "The app used its one attempt. Enter your password to test again or enable every boot.";
                }
                else if (!armed && !saved && !paused)
                {
                    state.Text = "Disabled";
                    help.Text = "The service stays installed. Enter your current Windows password to enable automatic sign-in.";
                }
                else
                {
                    state.Text = "Automatic sign-in paused";
                    state.ForeColor = warning;
                    help.Text = GuestSetup.Marked("rejected") ? "Windows rejected the saved password. Enter the current password to enable sign-in again." :
                        GuestSetup.Marked("paused") && decision == Decision.Allow ?
                        "Check your Windows lock settings. Enter your password to resume, or choose Disable to remove the saved password." :
                        "Check Windows compatibility. Enter your password to resume on this version, or choose Disable to remove the saved password.";
                }
                disable.Visible = canDisable = armed || saved || paused;
                keepPassword = active;
            }
            else
            {
                GuestSetup.CheckConflicts(user);
                Compatibility.LastBoot();
                bool logging = RestartSignOn.HistoryEnabled();
                if (logging) RestartSignOn.Checkpoint();
                state.Text = "Set up automatic sign-in";
                help.Text = logging
                    ? "Setup turns on Windows restart sign-in (ARSO). The app saves your encrypted password for one boot or keeps it until you uninstall."
                    : "Setup enables restart sign-in (ARSO) and the LSA event log. It saves your encrypted password.";
            }
            // Leave removal and, for an active installation, Disable available.
            // Opening the manager never changes an existing installation.
            try { LockPolicy.RequireLockAllowed(user.Sid); }
            catch (Exception e)
            {
                state.ForeColor = warning;
                state.Text = "Check Windows lock settings";
                help.Text = e.Message + (canDisable ? " Choose Disable before restarting." :
                                         installed ? " You can still uninstall the app." : " Setup cannot continue.");
                return;
            }
            accounts.Items.Add(user);
            accounts.SelectedIndex = 0;
        }
        catch (Exception e)
        {
            state.ForeColor = warning;
            state.Text = installed ? "Removal available" : "Setup unavailable";
            help.Text = e.Message;
            return;
        }
        Controls["accountLabel"].Text = "Signed-in Windows account";
        field.Text = appUpdate ? "&Windows password  (leave blank to keep it, never a PIN)" :
                     active ? "&Windows password  (optional for Save changes, never a PIN)" :
                              "&Windows password  (never enter a Windows Hello PIN)";
        Controls["accountLabel"].Visible = accounts.Visible = password.Visible = field.Visible = true;
        Controls["updateLabel"].Visible = updates.Visible = true;
        updates.SelectedIndex = (int)policy;
        ShowUpdateChoice();
        secondary.SetBounds(221, 486, 141, 39);
        primary.SetBounds(369, 486, 155, 39);
        secondary.Text = "Test on next boot";
        secondary.Visible = secondary.Enabled = canTest = true;
        primary.BackColor = blue;
        primary.Text = appUpdate ? "Update app" : active ? "Save changes" : "Enable every boot";
        primary.Visible = primary.Enabled = true;
    }
#endif

    void Confirm()
    {
        confirming = true;
        password.Clear();
        password.Visible = field.Visible = uninstall.Visible = false;
        Controls["updateLabel"].Visible = updates.Visible = false;
        state.Text = "Remove Always Locked Autologin?";
        state.ForeColor = warning;
#if OWNER_TRIAL
        disable.Visible = false;
        Controls["accountLabel"].Visible = accounts.Visible = false;
        help.Text = "Remove the app and saved password. Turn off Windows restart sign-in for the original account, even if it was on before setup.";
#else
        help.Text = "Remove the saved password, service and sign-in components. Restore the settings changed during setup.";
#endif
        feedback.ForeColor = ink;
        feedback.Text = "Keep your account, files, Startup apps and shortcuts.";
        secondary.SetBounds(177, 486, 150, 39);
        primary.SetBounds(336, 486, 188, 39);
        secondary.BackColor = Color.White;
        secondary.ForeColor = ink;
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
        if (confirming) { Run("Restoring Windows settings...", GuestSetup.Remove); return; }
        if (Recovery.SafeMode) return;
        var account = (GuestAccount)accounts.SelectedItem;
        var mode = (UpdateMode)updates.SelectedIndex;
        string success = null;
#if OWNER_TRIAL
        if (!canTest || account == null) return;
        if (appUpdate && !once) success = "App updated. Windows password verified and saved.";
        if (!once && keepPassword && password.TextLength == 0)
        {
            Run(appUpdate ? "Updating the app..." : "Saving the update setting...", delegate {
                GuestSetup.Enable(account, null, mode, false);
            }, appUpdate ? "App updated. Settings saved. Your saved password is unchanged." :
                           "Update setting saved. Your saved password is unchanged.");
            return;
        }
#endif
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
        }, success);
    }

    void Run(string progress, Action action, string success = null)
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
#if OWNER_TRIAL
                const string removed = "Uninstalled. Windows restart sign-in is off for the original account.";
#else
                const string removed = "Uninstalled. Windows controls sign-in again.";
#endif
                feedback.Text = error ?? success ?? (removing ? removed :
                    GuestSetup.Marked("armed") ? "Password verified and saved. Ready for the next boot." :
                    "Saved password removed. The service remains installed.");
            });
        });
    }
}
