using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Runs as the signed-in user on their ordinary desktop, never in the service.
internal static class DesktopNotice
{
    [DllImport("user32.dll")]
    static extern IntPtr GetShellWindow();

    static bool Pending()
    {
        if (!File.Exists(Bench.Root + "installed")) return false;
        if (File.Exists(Bench.Root + "paused")) return true;
        // Windows may sign in before the service has renamed the marker.
        if (!File.Exists(Bench.Root + "armed")) return false;
        UpdateMode mode;
        Decision decision = Compatibility.Evaluate(out mode);
        return decision == Decision.Pause || decision == Decision.Unknown;
    }

    internal static void StartIfPaused()
    {
        if (!Pending() || SystemInformation.BootMode != BootMode.Normal) return;
        using (Process.Start(new ProcessStartInfo(Bench.Root + "Entry.exe", "--pause")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Bench.Root
        })) {}
    }

    static bool Ready(int session)
    {
        return LabSession.ConsoleId() == session && LabSession.State(session) == 1 &&
               GetShellWindow() != IntPtr.Zero;
    }

    internal static void ShowWhenReady(int session)
    {
        if (SystemInformation.BootMode != BootMode.Normal) return;
        bool first;
        using (var single = new Mutex(false, @"Local\AlwaysLockedAutologin.PauseNotice", out first))
        {
            if (!first) return;
            while (Pending())
            {
                if (Ready(session))
                {
                    Thread.Sleep(500);
                    if (Ready(session) && Pending())
                    {
                        Show();
                        return;
                    }
                }
                Thread.Sleep(1000);
            }
        }
    }

    static void Show()
    {
        Application.EnableVisualStyles();
        UpdateMode mode;
        string reason = Compatibility.Evaluate(out mode) == Decision.Unknown
            ? "The app could not check the Windows version or your settings."
            : "Your Windows version changed.";
        using (var icon = NoticeIcon())
        using (var window = new Form())
        using (var title = new Font("Segoe UI", 14, FontStyle.Bold))
        using (var body = new Font("Segoe UI", 10))
        using (var refresh = new System.Windows.Forms.Timer { Interval = 1000 })
        {
            window.Text = "Always Locked Autologin";
            if (icon != null) window.Icon = icon;
            window.StartPosition = FormStartPosition.CenterScreen;
            window.FormBorderStyle = FormBorderStyle.FixedSingle;
            window.MinimizeBox = window.MaximizeBox = false;
            window.BackColor = Color.White;
            window.ClientSize = new Size(480, 182);
            window.AutoScaleDimensions = new SizeF(96, 96);
            window.AutoScaleMode = AutoScaleMode.Dpi;
            window.Controls.Add(new Label {
                Text = "Automatic sign-in paused", Font = title, ForeColor = Color.FromArgb(153, 74, 0),
                Bounds = new Rectangle(24, 18, 432, 35)
            });
            window.Controls.Add(new Label {
                Text = reason + " Windows can still sign you in after a prepared restart.\r\n\r\n" +
                       "To resume automatic sign-in on other boots, open Always Locked Autologin and choose Enable every boot.",
                Font = body, ForeColor = Color.FromArgb(31, 51, 76),
                Bounds = new Rectangle(24, 60, 432, 114)
            });
            refresh.Tick += delegate { if (!Pending()) window.Close(); };
            refresh.Start();
            Application.Run(window);
        }
    }

    static Icon NoticeIcon()
    {
        // A WinForms window does not inherit the EXE's embedded icon.
        try { return Icon.ExtractAssociatedIcon(typeof(DesktopNotice).Assembly.Location); }
        catch (Exception) { return null; } // Always display the warning.
    }
}
