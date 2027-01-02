// SPDX-License-Identifier: GPL-2.0-or-later
#define WIN32_LEAN_AND_MEAN
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <wtsapi32.h>
#include "shared.h"
#include "Scope.h"
#include "WindowsLock.h"
#include "LockProgress.h"
DWORD _tls_index;
static const char *role;
static DWORD sid;
static LockProgress progress;
static BOOL loggedOff;
static HANDLE stopping;

static void traceLock(const char *event, DWORD value);

// A switch can occur between matching polls. Withdraw approval on delivery,
// even if Winlogon is already back. Never wait for the provider to respond.
static void CALLBACK observeSwitch(HWINEVENTHOOK hook, DWORD event, HWND window, LONG object,
                                   LONG child, DWORD thread, DWORD time)
{
    if (event != EVENT_SYSTEM_DESKTOPSWITCH)
        return;
    if (stopping)
    {
        if (!SetEvent(stopping))
            ExitProcess(14);
        traceLock("switch", 1);
        return;
    }
#ifdef LAB_OBSERVE_SIGN_IN
    // QEMU observer only. The desktop at delivery need not be the destination.
    SYSTEMTIME arrival;
    GetLocalTime(&arrival);
    DWORD desktop = inputDesk();
    recordAt(role, "switch_tick", time, arrival);
    recordAt(role, "switch_desk", desktop, arrival);
#endif
}

// The lock and input helpers pump WTS messages on the same thread that
// requests a lock or releases input. Keep trace file I/O off that path.
// Only the diagnostic observer needs live session readings.
static struct
{
    const char *event;
    DWORD value;
    SYSTEMTIME time;
} pendingTrace[64];
static DWORD traceCount;
static BOOL deferTrace, traceOverflow;

static void traceLock(const char *event, DWORD value)
{
    if (!deferTrace)
    {
        record(role, event, value);
        return;
    }
    if (traceCount == ARRAYSIZE(pendingTrace))
    {
        traceOverflow = TRUE;
        return;
    }
    DWORD i = traceCount++;
    pendingTrace[i].event = event;
    pendingTrace[i].value = value;
    GetLocalTime(&pendingTrace[i].time);
}

static void finishTrace(void)
{
    for (DWORD i = 0; i < traceCount; ++i)
        recordAt(role, pendingTrace[i].event, pendingTrace[i].value, pendingTrace[i].time);
    record(role, traceOverflow ? "overflow" : "flushed", traceCount);
}

// One bounded recovery check after releasing input. Never race a live
// provider or delay the lock while waiting for registry access.
// Keep trace file I/O out of this helper so registry cleanup precedes flushing.
static LockCheck recoverAbandonedRequest(HANDLE provider, DWORD providerPid, LONG *openError)
{
    LockCheck none = {0};
    LockReceipt receipt;
    DWORD size = sizeof(receipt);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, RECEIPT_PATH, LOCK_RECEIPT, RRF_RT_REG_BINARY | RRF_SUBKEY_WOW6464KEY,
                     NULL, &receipt, &size) || size != sizeof(receipt) ||
        receipt.helper != GetCurrentProcessId() || !receipt.provider)
        return none;
    if (provider && receipt.provider == providerPid)
    {
        if (WaitForSingleObject(provider, 0) != WAIT_OBJECT_0)
            return none;
    }
    else
    {
        HANDLE process = OpenProcess(SYNCHRONIZE, FALSE, receipt.provider);
        if (process)
        {
            DWORD status = WaitForSingleObject(process, 0);
            CloseHandle(process);
            if (status != WAIT_OBJECT_0)
                return none;
        }
        else if (GetLastError() != ERROR_INVALID_PARAMETER)
            return none;
    }
    HKEY key;
    LONG rc = RegOpenKeyExW(HKEY_LOCAL_MACHINE, WINLOGON_PATH, 0, LOCK_ACCESS, &key);
    if (rc)
    {
        *openError = rc;
        return none;
    }
    LockCheck check = removeWindowsLock(key, &receipt.stamp, FALSE);
    RegCloseKey(key);
    return check;
}

static BOOL parseU32(const WCHAR **cursor, DWORD *out)
{
    const WCHAR *p = *cursor;
    while (*p == L' ')
        ++p;
    if (*p < L'0' || *p > L'9')
        return FALSE;
    ULONGLONG value = 0;
    while (*p >= L'0' && *p <= L'9')
    {
        value = value * 10 + (DWORD)(*p - L'0');
        if (value > 0xffffffffULL)
            return FALSE;
        ++p;
    }
    if (*p && *p != L' ')
        return FALSE;
    *out = (DWORD)value;
    *cursor = p;
    return TRUE;
}

static LRESULT CALLBACK receive(HWND w, UINT m, WPARAM a, LPARAM b)
{
    if (m == WM_WTSSESSION_CHANGE && (DWORD)b == sid)
    {
        // A session change invalidates the vacant console the service saw.
        // Withdraw before tracing or pumping another message. After handoff
        // the provider no longer waits on this event. Keep locking as usual.
        if (stopping && !SetEvent(stopping))
            ExitProcess(14);
        traceLock("WTS", (DWORD)a);
        observeSession(&progress, (DWORD)a, GetTickCount());
        if (a == WTS_SESSION_LOGOFF)
            loggedOff = 1;
    }
    return DefWindowProcW(w, m, a, b);
}

static DWORD flags(BOOL requireSignedInState)
{
    LPWSTR p = 0;
    DWORD n = 0, v = 9;
    if (WTSQuerySessionInformationW(NULL, sid, WTSSessionInfoEx, &p, &n) && p)
    {
        const WTSINFOEXW *info = (const WTSINFOEXW *)p;
        if (n >= FIELD_OFFSET(WTSINFOEXW, Data.WTSInfoExLevel1.SessionFlags) + sizeof(LONG) &&
            info->Level == 1 && info->Data.WTSInfoExLevel1.SessionId == sid &&
            (!requireSignedInState || info->Data.WTSInfoExLevel1.SessionState == WTSActive ||
             info->Data.WTSInfoExLevel1.SessionState == WTSDisconnected))
            v = info->Data.WTSInfoExLevel1.SessionFlags;
        WTSFreeMemory(p);
    }
    return v;
}

#ifdef LAB_DISPLAY_PROBE
#include "../../tests/qemu/DisplayProbe.h"
// QEMU only. Every second fallback boot leaves input unblocked so the test can
// tell whether the session itself accepts input before Windows locks it.
static BOOL holdInput(BOOL hold)
{
    static BOOL open;
    if (hold)
    {
        DWORD boots = 0, size = sizeof(boots);
        RegGetValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\HomeRecoveryLab", L"ProbeBoots",
                     RRF_RT_REG_DWORD | RRF_SUBKEY_WOW6464KEY, NULL, &boots, &size);
        open = boots & 1;
        ++boots;
        RegSetKeyValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\HomeRecoveryLab", L"ProbeBoots", REG_DWORD,
                        &boots, sizeof(boots));
        record(role, "probe_open", open);
    }
    return open || BlockInput(hold);
}
#else
#define holdInput BlockInput
#endif

void WINAPI WinMainCRTStartup(void)
{
    int c = caseNum();
    if (c != 1 || !exists(L"used.once"))
        ExitProcess(2);
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &sid) || !sid)
        ExitProcess(3);
    WCHAR cmd[340];
    lstrcpynW(cmd, GetCommandLineW(), 340);
    const WCHAR *cursor = cmd;
    if (*cursor == L'"')
    {
        ++cursor;
        while (*cursor && *cursor != L'"')
            ++cursor;
        if (*cursor == L'"')
            ++cursor;
    }
    else
        while (*cursor && *cursor != L' ')
            ++cursor;
    DWORD roleNum = 0, providerPid = 0, createHi = 0, createLo = 0;
    if (!parseU32(&cursor, &roleNum) || roleNum < 1 || roleNum > 4)
        ExitProcess(4);
    int id = (int)roleNum;
    HANDLE provider = NULL;
    if (parseU32(&cursor, &providerPid))
    {
        if (!providerPid || !parseU32(&cursor, &createHi) || !parseU32(&cursor, &createLo))
            ExitProcess(4);
        if (id != 3)
        {
            provider = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, providerPid);
            FILETIME ct = {0}, et = {0}, kt = {0}, ut = {0};
            if (!provider || !GetProcessTimes(provider, &ct, &et, &kt, &ut) ||
                ct.dwHighDateTime != createHi || ct.dwLowDateTime != createLo)
            {
                if (provider)
                    CloseHandle(provider);
                ExitProcess(16);
            }
        }
    }
#if defined(OWNER_TRIAL) && !defined(LAB_OBSERVE_SIGN_IN)
    if (id == 3)
        ExitProcess(4);
#endif
#ifdef OWNER_TRIAL
    if (inputDesk() != 0)
        ExitProcess(4);
#endif
    role = id == 1 ? "First" : id == 2 ? "Second" : id == 3 ? "Observe" : "Input";
    WNDCLASSW cls = {0};
    cls.lpfnWndProc = receive;
    cls.hInstance = GetModuleHandleW(NULL);
    cls.lpszClassName = L"BenchSignal";
    if (!RegisterClassW(&cls))
        ExitProcess(5);
    if (id == 1 || id == 2)
    {
        stopping = OpenEventW(EVENT_MODIFY_STATE, FALSE, LOCK_STOPPING_EVENT);
        if (!stopping)
            ExitProcess(13);
    }
    HWND win = CreateWindowExW(0, cls.lpszClassName, L"", WS_POPUP, 0, 0, 0, 0, 0, 0, cls.hInstance, 0);
    if (!win || !WTSRegisterSessionNotification(win, NOTIFY_FOR_THIS_SESSION))
    {
        record(role, "register_error", GetLastError());
        ExitProcess(6);
    }
    HANDLE cancel = OpenEventW(SYNCHRONIZE, FALSE, INPUT_CANCEL_EVENT);
    if (!cancel)
        ExitProcess(9);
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
        HANDLE ready = OpenEventW(EVENT_MODIFY_STATE, FALSE, INPUT_READY_EVENT);
        if (!ready)
            ExitProcess(10);
        DWORD began = GetTickCount();
        BOOL held = holdInput(TRUE);
        if (!held)
        {
            record(role, "held", 0);
            ExitProcess(8);
        }
        deferTrace = TRUE;
        traceLock("held", 1);
        if (!SetEvent(ready))
        {
            BlockInput(FALSE);
            ExitProcess(11);
        }
        mark(L"input.ok");
        BOOL cancelled = FALSE, timedOut = FALSE, providerExited = FALSE;
        DWORD previous = began, charged = 0, stalled = 0, postStall = 0;
        BOOL postLogon = FALSE, armed = FALSE;
        for (;;)
        {
            MSG msg;
            for (int i = 0; i < 64 && PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE); ++i)
                DispatchMessageW(&msg);
            // Count the last gap even if the lock arrived during a pause.
            DWORD now = GetTickCount(), gap = now - previous;
            previous = now;
            charged += gap > 1000 ? 1000 : gap;
            if (gap > 1000)
            {
                stalled += gap - 1000;
                // A notification first seen during this poll cannot establish
                // that the preceding gap occurred after sign-in.
                if (postLogon)
                    postStall += gap - 1000;
            }
            if (loggedOff || progress.returned)
                break;
            if (canConfirmLock(&progress) && flags(TRUE) == 0)
            {
                traceLock("locked", 1);
                break;
            }
            if (!progress.signedIn && WaitForSingleObject(cancel, 0) == WAIT_OBJECT_0)
            {
                cancelled = TRUE;
                break;
            }
            if (!progress.signedIn && automaticSession(sid))
                armed = TRUE;
            else if (!progress.signedIn && armed)
            {
                cancelled = TRUE;
                break;
            }
            if (!progress.signedIn && !armed && provider &&
                WaitForSingleObject(provider, 0) == WAIT_OBJECT_0)
            {
                BOOL hasSession = automaticSession(sid);
                if (hasSession)
                    armed = TRUE;
                else if (providerAbandonedBeforeSignIn(&progress, armed, TRUE, hasSession))
                {
                    cancelled = TRUE;
                    providerExited = TRUE;
                    break;
                }
            }
            if (progress.signedIn && !postLogon)
            {
                postLogon = TRUE;
                charged = 0;
            }
            // Budget each phase separately. A slow helper does not prove that
            // the entire OS froze, so keep an absolute recovery deadline.
            if (charged >= (postLogon ? 25000u : 30000u) || now - began >= 300000)
            {
                timedOut = TRUE;
                break;
            }
            HANDLE waits[2];
            DWORD count = 0;
            if (!progress.signedIn)
            {
                waits[count++] = cancel;
                if (!armed && provider)
                    waits[count++] = provider;
            }
            DWORD wait = MsgWaitForMultipleObjects(count, waits, FALSE, 40, QS_ALLINPUT);
            if (count && wait == WAIT_OBJECT_0)
            {
                cancelled = TRUE;
                break;
            }
            if (count == 2 && wait == WAIT_OBJECT_0 + 1)
            {
                BOOL hasSession = automaticSession(sid);
                if (hasSession)
                    armed = TRUE;
                else if (providerAbandonedBeforeSignIn(&progress, armed, TRUE, hasSession))
                {
                    cancelled = TRUE;
                    providerExited = TRUE;
                    break;
                }
            }
        }
        // Withdraw readiness before releasing input. The process and its
        // receipt key can remain alive for cleanup after the release.
        BOOL withdrawn = ResetEvent(ready);
        // Capture both ends of the call before any trace I/O can delay them.
        SYSTEMTIME before, after;
        GetLocalTime(&before);
        BOOL released = holdInput(FALSE);
        // If release failed, exit before any file I/O. Windows restores
        // input when the blocking thread exits.
        if (!withdrawn || !released)
            ExitProcess(12);
        GetLocalTime(&after);
        DWORD elapsed = GetTickCount() - began;
        CloseHandle(ready);
        CloseHandle(cancel);
        LONG openError = 0;
        LockCheck abandoned = recoverAbandonedRequest(provider, providerPid, &openError);
        if (provider)
            CloseHandle(provider);
        finishTrace();
        if (providerExited)
            record(role, "provider_exited", 1);
        if (cancelled)
            record(role, "cancelled", 1);
        else if (timedOut)
            record(role, "timeout", 1);
        if (stalled)
        {
            record(role, "stall_ms", stalled);
            record(role, "stall_post_ms", postStall);
        }
        recordAt(role, "release_begin", 1, before);
        recordAt(role, "released", released, after);
        record(role, "elapsed", elapsed);
        if (openError)
            record(role, "native_open_error", openError);
        else if (abandoned.event)
            recordLockCheck(role, abandoned);
        WTSUnRegisterSessionNotification(win);
        ExitProcess(0);
    }
    if (stopping)
    {
        record(role, "defer", 1);
        deferTrace = TRUE;
    }
    HWINEVENTHOOK switches = NULL;
    if (stopping || id == 3)
        switches = SetWinEventHook(EVENT_SYSTEM_DESKTOPSWITCH, EVENT_SYSTEM_DESKTOPSWITCH,
                                   NULL, observeSwitch, 0, 0, WINEVENT_OUTOFCONTEXT);
    if (stopping && !switches)
    {
        SetEvent(stopping);
        record(role, "switch_unavailable", 1);
        ExitProcess(15);
    }
    record(role, "ready", c);
#ifdef LAB_OBSERVE_SIGN_IN
    if (id == 3)
        record(role, "switch_monitor", switches != NULL);
#endif
#ifdef LAB_DISPLAY_PROBE
    if (id == 3)
        startProbe();
#endif
    mark(id == 1 ? L"a.ok" : id == 2 ? L"b.ok" : L"c.ok");
    DWORD start = GetTickCount(), prev = start, worst = 0, lastD = 100, lastF = 100, beat = 0, probe = 0;
    DWORD charged = 0, lastTry = 0;
#ifdef LAB_OBSERVE_SIGN_IN
    DWORD lastConsole = sid;
#endif
    BOOL postLogon = FALSE, standby = FALSE, armed = FALSE;
    while (GetTickCount() - start < 300000)
    {
        MSG msg;
        while (PeekMessageW(&msg, NULL, 0, 0, PM_REMOVE))
            DispatchMessageW(&msg);
        DWORD now = GetTickCount();
        DWORD step = now - prev;
        charged += step > 1000 ? 1000 : step;
        if (loggedOff || (!progress.signedIn && WaitForSingleObject(cancel, 0) == WAIT_OBJECT_0))
            break;
        if (id != 3 && !progress.signedIn && !armed && provider &&
            WaitForSingleObject(provider, 0) == WAIT_OBJECT_0)
        {
            BOOL hasSession = automaticSession(sid);
            if (hasSession)
                armed = TRUE;
            else if (providerAbandonedBeforeSignIn(&progress, armed, TRUE, hasSession))
            {
                traceLock("provider_exited", 1);
                break;
            }
        }
        if (progress.signedIn && !postLogon)
        {
            postLogon = TRUE;
            charged = 0;
        }
        if (id != 3 && (progress.returned || charged >= (postLogon ? 15000u : 92000u)))
            break;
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
#ifdef LAB_OBSERVE_SIGN_IN
                // Bracket the WTS query without file I/O between samples.
                // The input desktop may change independently of the lock flag.
                SYSTEMTIME startQuery, endQuery;
                GetLocalTime(&startQuery);
                DWORD consoleBefore = WTSGetActiveConsoleSessionId();
                DWORD before = inputDesk();
                DWORD f = flags(FALSE);
                DWORD after = inputDesk();
                DWORD consoleAfter = WTSGetActiveConsoleSessionId();
                GetLocalTime(&endQuery);
                if (f != lastF || before != d || after != before ||
                    consoleBefore != lastConsole || consoleAfter != consoleBefore)
                {
                    if (lastF == 100)
                        recordAt(role, "session", sid, startQuery);
                    recordAt(role, "console_begin", consoleBefore, startQuery);
                    recordAt(role, "query_begin", before, startQuery);
                    recordAt(role, "state", f, endQuery);
                    recordAt(role, "query_end", after, endQuery);
                    recordAt(role, "console_end", consoleAfter, endQuery);
                    lastConsole = consoleAfter;
                    lastF = f;
                }
#else
                DWORD f = flags(FALSE);
                if (f != lastF)
                {
                    lastF = f;
                    record(role, "state", f);
                }
#endif
            }
            if (now - beat >= 3000)
            {
                beat = now;
                record(role, "sample", lastD * 10 + lastF);
                record(role, "gap", worst);
            }
        }
        else if (progress.signedIn)
        {
            if (canConfirmLock(&progress) && flags(TRUE) == 0)
                break;
            if (!automaticSession(sid))
            {
                traceLock("manual_sid", sid);
                break;
            }
            // An accepted request is not confirmation. Allow a second
            // request if the same automatic session still needs a lock.
            if ((id == 1 || now - progress.logonTick > 240) && (!lastTry || now - lastTry >= 1000))
            {
                lastTry = now;
                if (id == 2 && !standby && exists(L"lock.sent"))
                {
                    standby = TRUE;
                    traceLock("standby", 1);
                }
                else if (flags(FALSE) == 1)
                {
                    traceLock("desk", inputDesk());
                    BOOL ok = LockWorkStation();
                    traceLock("request", ok);
                    if (ok)
                        mark(L"lock.sent");
                }
            }
        }
        HANDLE waits[2];
        DWORD count = 0;
        if (!progress.signedIn)
        {
            waits[count++] = cancel;
            if (id != 3 && !armed && provider)
                waits[count++] = provider;
        }
        MsgWaitForMultipleObjects(count, waits, FALSE,
                                  now - start < 18000 ? 5 : 28, QS_ALLINPUT);
    }
    // Revoke readiness before any exit work that can block.
    if (stopping && !SetEvent(stopping))
        ExitProcess(14);
    if (switches)
        UnhookWinEvent(switches);
    WTSUnRegisterSessionNotification(win);
    if (provider)
        CloseHandle(provider);
    if (deferTrace)
        finishTrace();
    record(role, "finalgap", worst);
    ExitProcess(0);
}
