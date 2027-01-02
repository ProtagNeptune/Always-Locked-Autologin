// SPDX-License-Identifier: GPL-2.0-or-later
// QEMU only. An ordinary window in the signed-in user's session that reports
// how test input reaches it. Names three test keys. Counts any other key.
using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

class KeyListener : Form
{
    delegate IntPtr Hook(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct Device
    {
        public ushort page, usage;
        public uint flags;
        public IntPtr window;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int id, Hook hook, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterRawInputDevices(Device[] devices, uint count, int size);
    [DllImport("user32.dll")]
    static extern uint GetRawInputData(IntPtr input, uint command, byte[] data, ref int size, int header);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string name);

    static readonly BlockingCollection<string> lines = new BlockingCollection<string>();
    static readonly string[] channels = { "focus", "raw", "hook", "hotkey", "poll" };
    static readonly int[] others = new int[channels.Length];
    static volatile string now = "state=-3 desktop=unknown";
    Hook keyHook, mouseHook; // Keep the callbacks alive.
    IntPtr window;

    internal static void Start(Action<string> write)
    {
        var writer = new Thread(() =>
        {
            foreach (string line in lines.GetConsumingEnumerable())
                write(line);
        });
        writer.IsBackground = true;
        writer.Start();
        var ui = new Thread(() => Application.Run(new KeyListener()));
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
    }

    static string KeyName(int key)
    {
        return key == 0x75 ? "F6" : key == 0x76 ? "F7" : key == 0x20 ? "space" : null;
    }

    static void Line(string text)
    {
        lines.Add(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff") + " KEYS " + text);
    }

    void Seen(int channel, string name)
    {
        if (name == null)
            Interlocked.Increment(ref others[channel]);
        else
            Line("via=" + channels[channel] + " input=" + name + " " + now + " front=" +
                 (GetForegroundWindow() == window));
    }

    KeyListener()
    {
        Text = "Key test";
        StartPosition = FormStartPosition.Manual;
        Location = new Point(900, 60);
        ClientSize = new Size(240, 80);
        BackColor = Color.DarkSlateBlue;
        KeyPreview = true;
        KeyDown += (s, e) => Seen(0, KeyName(e.KeyValue));
        MouseDown += (s, e) => Seen(0, "click");
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        window = Handle;
        var devices = new Device[2];
        devices[0].page = devices[1].page = 1;
        devices[0].usage = 6;
        devices[1].usage = 2;
        devices[0].flags = devices[1].flags = 0x100; // Receive input in the background.
        devices[0].window = devices[1].window = window;
        bool raw = RegisterRawInputDevices(devices, 2, Marshal.SizeOf(typeof(Device)));
        bool hotkey = RegisterHotKey(window, 1, 0, 0x76);
        keyHook = (code, message, data) =>
        {
            if (code == 0 && ((int)message == 0x100 || (int)message == 0x104))
                Seen(2, KeyName(Marshal.ReadInt32(data)));
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        };
        mouseHook = (code, message, data) =>
        {
            if (code == 0 && (int)message == 0x201)
                Seen(2, "click");
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        };
        IntPtr module = GetModuleHandle(null);
        bool hooks = SetWindowsHookEx(13, keyHook, module, 0) != IntPtr.Zero;
        hooks &= SetWindowsHookEx(14, mouseHook, module, 0) != IntPtr.Zero;
        bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        Line("ready elevated=" + admin + " raw=" + raw + " hotkey=" + hotkey + " hook=" + hooks);
        var sampler = new Thread(Sample);
        sampler.IsBackground = true;
        sampler.Start();
    }

    void Sample()
    {
        int[] keys = { 0x75, 0x76, 0x20, 1 };
        var down = new bool[keys.Length];
        string counts = null;
        for (int pass = 0;; pass++)
        {
            string next = "state=" + InputTest.State() + " desktop=" + InputTest.Desktop();
            if (next != now)
            {
                now = next;
                Line("now " + next + " front=" + (GetForegroundWindow() == window));
            }
            for (int i = 0; i < keys.Length; i++)
            {
                bool held = (GetAsyncKeyState(keys[i]) & 0x8000) != 0;
                if (held && !down[i])
                    Seen(4, i == 3 ? "click" : KeyName(keys[i]));
                down[i] = held;
            }
            if (pass % 200 == 0)
            {
                string total = String.Join(",", others);
                if (total != counts)
                    Line("other focus,raw,hook,hotkey,poll=" + (counts = total) + " " + next);
            }
            Thread.Sleep(5);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312)
            Seen(3, "F7");
        if (m.Msg == 0xFF)
        {
            var data = new byte[128];
            int size = data.Length, header = 8 + 2 * IntPtr.Size;
            if (GetRawInputData(m.LParam, 0x10000003, data, ref size, header) != 0xffffffff)
            {
                // A key going down, or the left button going down.
                if (data[0] == 1 && (data[header + 2] & 1) == 0)
                    Seen(1, KeyName(BitConverter.ToUInt16(data, header + 6)));
                else if (data[0] == 0 && (data[header + 4] & 1) != 0)
                    Seen(1, "click");
            }
        }
        base.WndProc(ref m);
    }
}
