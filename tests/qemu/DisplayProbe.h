// SPDX-License-Identifier: GPL-2.0-or-later
// QEMU display probe. Only Helper.c includes this, with LAB_DISPLAY_PROBE.
// One locked page lets the host sample the guest state without serial I/O.
// It counts input events and never stores key codes.
#include <stddef.h>

enum
{
    PROBE_READY = 1,
    PROBE_PREVIOUS, // end of the last WTS query with the old reading
    PROBE_BEGIN,
    PROBE_END,
    PROBE_DESK_PREVIOUS, // last 1 ms sample with the old input desktop
    PROBE_DESK,
    PROBE_KEY,
    PROBE_MOUSE,
    PROBE_PAINT,
    PROBE_MARK, // canary visible for this many ms, then 0
    PROBE_LAST_INPUT,
    PROBE_ERROR
};

typedef struct
{
    LONGLONG qpc;
    DWORD kind, value;
} ProbeEvent;

typedef struct
{
    BYTE magic[32];
    DWORD version, pid, session, eventLimit;
    LONGLONG frequency;
    volatile LONGLONG beat;     // QPC, written every pass of the clock thread
    volatile ULONGLONG utc;     // FILETIME read just after beat
    volatile LONGLONG worstBeat, worstQuery;
    volatile LONG desk, reading, queries, beats;
    volatile LONG keys, mouse, paints, inputTicks, controls;
    volatile LONG count;
    ProbeEvent events[240];
} ProbePage;
C_ASSERT(sizeof(ProbePage) <= 4096);

static ProbePage *probe;
static HWND canary;

static LONGLONG probeNow(void)
{
    LARGE_INTEGER t;
    QueryPerformanceCounter(&t);
    return t.QuadPart;
}

static void probeEvent(DWORD kind, DWORD value, LONGLONG qpc)
{
    LONG i = InterlockedIncrement(&probe->count) - 1;
    if (i >= (LONG)ARRAYSIZE(probe->events))
        return;
    probe->events[i].qpc = qpc;
    probe->events[i].value = value;
    MemoryBarrier();
    probe->events[i].kind = kind;
}

static HANDLE probeTimer(LONGLONG hundredNs)
{
    HANDLE t = CreateWaitableTimerExW(NULL, NULL, 2 /* high resolution */, TIMER_ALL_ACCESS);
    LARGE_INTEGER due;
    due.QuadPart = -hundredNs;
    LONG ms = (LONG)(hundredNs / 10000);
    if (t)
        SetWaitableTimer(t, &due, ms ? ms : 1, NULL, NULL, FALSE);
    else
        probeEvent(PROBE_ERROR, 1, probeNow());
    return t;
}

// The input desktop query is a local system call, so it can keep a 1 ms pace
// while the session query waits for the Terminal Services RPC server.
static DWORD WINAPI probeClock(void *unused)
{
    HANDLE timer = probeTimer(10000);
    LONGLONG last = probeNow();
    DWORD desk = inputDesk(), tick = 0;
    probe->desk = desk;
    probeEvent(PROBE_DESK, desk, last);
    LASTINPUTINFO info = {sizeof(info), 0};
    if (GetLastInputInfo(&info))
        tick = info.dwTime;
    for (;;)
    {
        if (timer)
            WaitForSingleObject(timer, 20);
        else
            Sleep(1);
        DWORD d = inputDesk();
        LONGLONG now = probeNow();
        ULARGE_INTEGER utc;
        FILETIME ft;
        GetSystemTimePreciseAsFileTime(&ft);
        utc.LowPart = ft.dwLowDateTime;
        utc.HighPart = ft.dwHighDateTime;
        probe->utc = utc.QuadPart;
        probe->beat = now;
        InterlockedIncrement(&probe->beats);
        if (now - last > probe->worstBeat)
            probe->worstBeat = now - last;
        if (d != desk)
        {
            probeEvent(PROBE_DESK_PREVIOUS, desk, last);
            probeEvent(PROBE_DESK, d, now);
            probe->desk = desk = d;
        }
        if (GetLastInputInfo(&info) && info.dwTime != tick)
        {
            tick = info.dwTime;
            if (InterlockedIncrement(&probe->inputTicks) <= 50)
                probeEvent(PROBE_LAST_INPUT, d, now);
        }
        last = now;
    }
}

static DWORD WINAPI probeSession(void *unused)
{
    HANDLE timer = probeTimer(20000);
    LONGLONG last = 0, unlocked = 0;
    DWORD old = 0xffffffff;
    BOOL controlled = FALSE;
    for (;;)
    {
        LONGLONG begin = probeNow();
        DWORD before = inputDesk(), f = flags(FALSE), after = inputDesk();
        LONGLONG end = probeNow();
        DWORD reading = before | (f & 15) << 4 | after << 8;
        InterlockedIncrement(&probe->queries);
        if (last && end - last > probe->worstQuery)
            probe->worstQuery = end - last;
        if (reading != old)
        {
            if (last)
                probeEvent(PROBE_PREVIOUS, old, last);
            probeEvent(PROBE_BEGIN, reading, begin);
            probeEvent(PROBE_END, reading, end);
            probe->reading = old = reading;
        }
        // Positive control. Flash the canary once the user has unlocked.
        if (reading != (1 | 1 << 4 | 1 << 8))
            unlocked = 0;
        else if (!unlocked)
            unlocked = end;
        else if (!controlled && canary && end - unlocked > probe->frequency * 8)
        {
            controlled = TRUE;
            PostMessageW(canary, WM_APP, 0, 0);
        }
        last = end;
        if (timer)
            WaitForSingleObject(timer, 20);
        else
            Sleep(2);
    }
}

static LRESULT CALLBACK canaryProc(HWND w, UINT m, WPARAM a, LPARAM b)
{
    if (m == WM_INPUT)
    {
        // Read the header alone. The key code is not needed.
        RAWINPUTHEADER head;
        UINT size = sizeof(head);
        LONGLONG now = probeNow();
        if (GetRawInputData((HRAWINPUT)b, RID_HEADER, &head, &size, sizeof(head)) != (UINT)-1)
        {
            BOOL key = head.dwType == RIM_TYPEKEYBOARD;
            if (InterlockedIncrement(key ? &probe->keys : &probe->mouse) <= 20)
                probeEvent(key ? PROBE_KEY : PROBE_MOUSE, probe->desk, now);
        }
    }
    if (m == WM_PAINT)
    {
        PAINTSTRUCT ps;
        HDC dc = BeginPaint(w, &ps);
        HBRUSH brush = CreateSolidBrush(RGB(255, 0, 255));
        FillRect(dc, &ps.rcPaint, brush);
        DeleteObject(brush);
        EndPaint(w, &ps);
        GdiFlush();
        if (InterlockedIncrement(&probe->paints) <= 20)
            probeEvent(PROBE_PAINT, probe->desk, probeNow());
        return 0;
    }
    if (m == WM_APP)
    {
        static const DWORD lengths[] = {17, 17, 33, 33, 50, 50, 100, 100, 200, 200};
        ShowWindow(w, SW_HIDE);
        Sleep(700);
        for (DWORD i = 0; i < ARRAYSIZE(lengths); ++i)
        {
            ShowWindow(w, SW_SHOWNOACTIVATE);
            UpdateWindow(w);
            probeEvent(PROBE_MARK, lengths[i], probeNow());
            Sleep(lengths[i]);
            ShowWindow(w, SW_HIDE);
            probeEvent(PROBE_MARK, 0, probeNow());
            Sleep(400);
        }
        ShowWindow(w, SW_SHOWNOACTIVATE);
        UpdateWindow(w);
        InterlockedIncrement(&probe->controls);
        return 0;
    }
    return DefWindowProcW(w, m, a, b);
}

// This window lives on the user's desktop from before sign-in. Showing that
// desktop puts magenta on the screen. Raw input shows whether keys or clicks
// reach any process on it, regardless of focus.
static DWORD WINAPI probeCanary(void *unused)
{
    HDESK desk = OpenDesktopW(L"Default", 0, FALSE,
                              DESKTOP_READOBJECTS | DESKTOP_WRITEOBJECTS | DESKTOP_CREATEWINDOW |
                                  DESKTOP_ENUMERATE | DESKTOP_HOOKCONTROL);
    if (!desk || !SetThreadDesktop(desk))
    {
        probeEvent(PROBE_ERROR, 0x1000 | GetLastError(), probeNow());
        return 1;
    }
    WNDCLASSW cls = {0};
    cls.lpfnWndProc = canaryProc;
    cls.hInstance = GetModuleHandleW(NULL);
    cls.lpszClassName = L"BenchCanary";
    RegisterClassW(&cls);
    HWND w = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, cls.lpszClassName, L"",
                             WS_POPUP, 1020, 20, 240, 160, 0, 0, cls.hInstance, 0);
    if (!w)
    {
        probeEvent(PROBE_ERROR, 0x2000 | GetLastError(), probeNow());
        return 2;
    }
    RAWINPUTDEVICE devices[2];
    devices[0].usUsagePage = devices[1].usUsagePage = 1;
    devices[0].usUsage = 6;
    devices[1].usUsage = 2;
    devices[0].dwFlags = devices[1].dwFlags = RIDEV_INPUTSINK;
    devices[0].hwndTarget = devices[1].hwndTarget = w;
    if (!RegisterRawInputDevices(devices, 2, sizeof(devices[0])))
        probeEvent(PROBE_ERROR, 0x3000 | GetLastError(), probeNow());
    ShowWindow(w, SW_SHOWNOACTIVATE);
    UpdateWindow(w);
    canary = w;
    probeEvent(PROBE_READY, 2, probeNow());
    MSG msg;
    while (GetMessageW(&msg, NULL, 0, 0) > 0)
        DispatchMessageW(&msg);
    return 0;
}

static void startProbe(void)
{
    probe = VirtualAlloc(NULL, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!probe || !VirtualLock(probe, 4096))
    {
        record(role, "probe_error", GetLastError());
        return;
    }
    LARGE_INTEGER f;
    QueryPerformanceFrequency(&f);
    probe->frequency = f.QuadPart;
    probe->version = 1;
    probe->pid = GetCurrentProcessId();
    probe->session = sid;
    probe->eventLimit = ARRAYSIZE(probe->events);
    probeEvent(PROBE_READY, 1, probeNow());
    // Build the tag at run time so file cache copies of the EXE never match.
    for (DWORD i = 0; i < sizeof(probe->magic); ++i)
        ((volatile BYTE *)probe->magic)[i] = (BYTE)(0xA7 ^ (i * 29 + 3));
    static LPTHREAD_START_ROUTINE const threads[] = {probeClock, probeSession, probeCanary};
    for (DWORD i = 0; i < ARRAYSIZE(threads); ++i)
    {
        HANDLE h = CreateThread(NULL, 0, threads[i], NULL, 0, NULL);
        if (!h)
        {
            record(role, "probe_error", GetLastError());
            continue;
        }
        if (i < 2)
            SetThreadPriority(h, THREAD_PRIORITY_TIME_CRITICAL);
        CloseHandle(h);
    }
    record(role, "display_probe", 1);
}
