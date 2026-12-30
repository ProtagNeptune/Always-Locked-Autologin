#define WIN32_LEAN_AND_MEAN
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <wtsapi32.h>
#include "shared.h"
#include "Scope.h"
DWORD _tls_index;
static const char *role;
static DWORD sid;
static volatile DWORD fired, locked, loggedOff;

static LRESULT CALLBACK receive(HWND w, UINT m, WPARAM a, LPARAM b)
{
    if (m == WM_WTSSESSION_CHANGE && (DWORD)b == sid)
    {
        record(role, "WTS", (DWORD)a);
        if (a == WTS_SESSION_LOGON)
            fired = GetTickCount();
        if (a == WTS_SESSION_LOCK)
            locked = 1;
        if (a == WTS_SESSION_LOGOFF)
            loggedOff = 1;
    }
    return DefWindowProcW(w, m, a, b);
}

static DWORD flags(void)
{
    LPWSTR p = 0;
    DWORD n = 0, v = 9;
    if (WTSQuerySessionInformationW(NULL, sid, WTSSessionInfoEx, &p, &n))
    {
        if (n >= 20)
            v = ((DWORD *)p)[4];
        WTSFreeMemory(p);
    }
    return v;
}

void WINAPI WinMainCRTStartup(void)
{
    int c = caseNum();
    if (c != 1 || !exists(L"used.once"))
        ExitProcess(2);
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &sid) || !sid)
        ExitProcess(3);
    WCHAR cmd[340];
    lstrcpynW(cmd, GetCommandLineW(), 340);
    int id = cmd[lstrlenW(cmd) - 1] - 48;
    if (id < 1 || id > 4)
        ExitProcess(4);
#ifdef OWNER_TRIAL
    if (id == 3 || inputDesk() != 0)
        ExitProcess(4);
#endif
    role = id == 1 ? "First" : id == 2 ? "Second" : id == 3 ? "Observe" : "Input";
    WNDCLASSW cls = {0};
    cls.lpfnWndProc = receive;
    cls.hInstance = GetModuleHandleW(NULL);
    cls.lpszClassName = L"BenchSignal";
    if (!RegisterClassW(&cls))
        ExitProcess(5);
    HWND win = CreateWindowExW(0, cls.lpszClassName, L"", WS_POPUP, 0, 0, 0, 0, 0, 0, cls.hInstance, 0);
    if (!win || !WTSRegisterSessionNotification(win, NOTIFY_FOR_THIS_SESSION))
    {
        record(role, "register_error", GetLastError());
        ExitProcess(6);
    }
    // Before sign-in the provider can cancel. After sign-in wait for a lock
    // notification and a locked state. A long scheduling gap can otherwise
    // consume the entire input timeout before Windows delivers logon.
    if (id == 4)
    {
        if (!exists(L"service.ok") || inputDesk() != 0)
        {
            record(role, "wrong_desktop", 1);
            ExitProcess(7);
        }
        HANDLE cancel = OpenEventW(SYNCHRONIZE, FALSE, INPUT_CANCEL_EVENT);
        if (!cancel)
        {
            record(role, "cancel_open_error", GetLastError());
            ExitProcess(9);
        }
        DWORD began = GetTickCount();
        BOOL held = BlockInput(TRUE);
        record(role, "held", held);
        if (!held)
            ExitProcess(8);
        mark(L"input.ok");
        BOOL cancelled = FALSE, timedOut = FALSE;
        DWORD previous = began, charged = 0;
        for (;;)
        {
            MSG msg;
            for (int i = 0; i < 64 && PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE); ++i)
                DispatchMessageW(&msg);
            // Count the last gap even if the lock arrived during a pause.
            DWORD now = GetTickCount(), gap = now - previous;
            previous = now;
            charged += gap > 1000 ? 1000 : gap;
            if (loggedOff)
                break;
            if (locked && flags() == 0)
            {
                record(role, "locked", 1);
                break;
            }
            // Charge at most one second per poll. Even repeated stalls
            // cannot extend the deadline past 90 s of elapsed time.
            if (charged >= 30000 || now - began >= 90000)
            {
                timedOut = TRUE;
                break;
            }
            DWORD count = fired ? 0 : 1;
            DWORD wait = MsgWaitForMultipleObjects(count, &cancel, FALSE, 40, QS_ALLINPUT);
            if (count && wait == WAIT_OBJECT_0)
            {
                cancelled = TRUE;
                break;
            }
        }
        BOOL released = BlockInput(FALSE);
        CloseHandle(cancel);
        if (cancelled)
            record(role, "cancelled", 1);
        else if (timedOut)
            record(role, "timeout", 1);
        if (previous - began > charged)
            record(role, "stall_ms", previous - began - charged);
        record(role, "released", released);
        record(role, "elapsed", GetTickCount() - began);
        WTSUnRegisterSessionNotification(win);
        ExitProcess(0);
    }
    record(role, "ready", c);
    mark(id == 1 ? L"a.ok" : id == 2 ? L"b.ok" : L"c.ok");
    DWORD start = GetTickCount(), prev = start, worst = 0, lastD = 100, lastF = 100, beat = 0, probe = 0;
    BOOL sent = FALSE;
    while (GetTickCount() - start < 92000)
    {
        MSG msg;
        while (PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE))
            DispatchMessageW(&msg);
        DWORD now = GetTickCount();
        if (now - prev > worst)
            worst = now - prev;
        prev = now;
        // Role 3 observes. Roles 1 and 2 request the lock.
        if (id == 3)
        {
            DWORD d = inputDesk();
            if (d != lastD)
            {
                lastD = d;
                record(role, "desktop", d);
            }
            if (now - probe > 35)
            {
                probe = now;
                DWORD f = flags();
                if (f != lastF)
                {
                    lastF = f;
                    record(role, "state", f);
                }
            }
            if (now - beat >= 3000)
            {
                beat = now;
                record(role, "sample", lastD * 10 + lastF);
                record(role, "gap", worst);
            }
        }
        else if (fired)
        {
            if (!sent && !automaticSession(sid))
            {
                record(role, "manual_sid", sid);
                break;
            }
            if (!sent && (id == 1 || now - fired > 240))
            {
                sent = TRUE;
                if (!exists(L"lock.sent") && flags() == 1)
                {
                    record(role, "desk", inputDesk());
                    BOOL ok = LockWorkStation();
                    record(role, "request", ok);
                    if (ok)
                        mark(L"lock.sent");
                }
                else
                    record(role, "standby", 1);
            }
            if (now - fired > 8500)
                break;
        }
        MsgWaitForMultipleObjects(0, NULL, FALSE, now - start < 18000 ? 5 : 28, QS_ALLINPUT);
    }
    record(role, "finalgap", worst);
    WTSUnRegisterSessionNotification(win);
    ExitProcess(0);
}
