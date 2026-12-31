// Synchronous sign-in script for the Windows package. Keep the automatic
// path independent of CLR startup. The optional update notice runs separately.
#define WIN32_LEAN_AND_MEAN
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <sddl.h>
#include <wtsapi32.h>
#include "shared.h"
#include "Scope.h"
DWORD _tls_index;

static BOOL targetUser(void)
{
    WCHAR name[192];
    HANDLE file = CreateFileW(FILE_AT(L"TestSid"), GENERIC_READ, FILE_SHARE_READ,
                              NULL, OPEN_EXISTING, 0, NULL);
    if (file == INVALID_HANDLE_VALUE)
        return FALSE;
    DWORD size;
    BOOL ok = ReadFile(file, name, sizeof(name), &size, NULL);
    CloseHandle(file);
    if (!ok || size < 2 || size >= sizeof(name) || size % 2)
        return FALSE;
    name[size / 2] = 0;
    PSID expected;
    if (!ConvertStringSidToSidW(name, &expected))
        return FALSE;
    HANDLE token;
    ok = FALSE;
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token))
    {
        union { TOKEN_USER user; BYTE space[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE]; } info;
        if (GetTokenInformation(token, TokenUser, &info, sizeof(info), &size))
            ok = EqualSid(info.user.User.Sid, expected);
        CloseHandle(token);
    }
    LocalFree(expected);
    return ok;
}

static DWORD readState(DWORD session, WTS_CONNECTSTATE_CLASS *connection)
{
    LPWSTR raw;
    DWORD size, value = 9;
    *connection = WTSInit;
    if (WTSQuerySessionInformationW(NULL, session, WTSSessionInfoEx, &raw, &size))
    {
        WTSINFOEXW *info = (WTSINFOEXW *)raw;
        if (size >= sizeof(*info) && info->Level == 1 && info->Data.WTSInfoExLevel1.SessionId == session)
        {
            *connection = info->Data.WTSInfoExLevel1.SessionState;
            value = info->Data.WTSInfoExLevel1.SessionFlags;
        }
        WTSFreeMemory(raw);
    }
    return value;
}

void WINAPI WinMainCRTStartup(void)
{
    DWORD session;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &session) || !session ||
        GetSystemMetrics(SM_CLEANBOOT) ||
        GetFileAttributesW(FILE_AT(L"installed")) == INVALID_FILE_ATTRIBUTES ||
        GetFileAttributesW(FILE_AT(L"journal")) == INVALID_FILE_ATTRIBUTES || !targetUser())
        ExitProcess(0);
    if (!automaticSession(session))
    {
        if (GetFileAttributesW(FILE_AT(L"armed")) == INVALID_FILE_ATTRIBUTES &&
            GetFileAttributesW(FILE_AT(L"paused")) == INVALID_FILE_ATTRIBUTES)
            ExitProcess(0);
        STARTUPINFOW si = {0};
        PROCESS_INFORMATION pi;
        si.cb = sizeof(si);
        WCHAR command[] = L"Notice.exe --pause";
        if (CreateProcessW(FILE_AT(L"Notice.exe"), command, NULL, NULL, FALSE, CREATE_NO_WINDOW,
                           NULL, NULL, &si, &pi))
        {
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
        ExitProcess(0);
    }
    WCHAR path[100];
    wsprintfW(path, SESSION_FMT, session);
    DWORD previous = GetTickCount(), elapsed = 0, retry = 0;
    BOOL attempted = FALSE, away = FALSE;
    DWORD sequence = 0, lockedSince = 0, deadline = 20000;
    for (;;)
    {
        DWORD now = GetTickCount(), step = now - previous;
        previous = now;
        elapsed += step > 1000 ? 1000 : step;
        DWORD confirmed = 0, size = sizeof(confirmed);
        LONG result = RegGetValueW(HKEY_LOCAL_MACHINE, path, L"Confirmed", RRF_RT_REG_DWORD,
                                   NULL, &confirmed, &size);
        WTS_CONNECTSTATE_CLASS connection;
        DWORD current = readState(session, &connection);
        // A confirmed lock can already have been unlocked by the owner.
        if ((result == ERROR_SUCCESS && confirmed == 1) ||
            (current == 0 && connection == WTSDisconnected))
            ExitProcess(0);
        BOOL here = connection == WTSActive && WTSGetActiveConsoleSessionId() == session;
        // If the service dies, independently verify a stable connected
        // lock. Never treat a missing state or a startup transition as one.
        if (here && current == 0)
        {
            if (!lockedSince || step > 1000) lockedSince = now;
            if (now - lockedSince >= 1000)
                ExitProcess(0);
        }
        else lockedSince = 0;
        if (connection == WTSDisconnected) away = TRUE;
        if (away && here)
        {
            away = FALSE;
            attempted = FALSE;
            elapsed = 0;
            deadline = 20000;
            retry = 1000;
        }
        BOOL exposed = current == 1 && here;
        if (exposed && elapsed >= retry)
        {
            LockWorkStation();
            retry = elapsed + 1000;
        }
        // Backstop a stopped service. Never sign out a disconnected session
        // while Windows is still updating the lock flag.
        if (exposed && elapsed >= deadline && result == ERROR_FILE_NOT_FOUND)
        {
            DWORD observed = 0, bytes = sizeof(observed);
            LONG rc = RegGetValueW(HKEY_LOCAL_MACHINE, path, L"WatchDisconnect", RRF_RT_REG_DWORD,
                                   NULL, &observed, &bytes);
            // Give each observed watchdog request its own grace period.
            // Only our own disconnect attempt can enable script sign-out.
            if (rc == ERROR_SUCCESS && observed != sequence)
            {
                sequence = observed;
                elapsed = retry = 0;
                deadline = 3000;
            }
            else if ((rc == ERROR_SUCCESS || rc == ERROR_FILE_NOT_FOUND) && automaticSession(session) &&
                RegGetValueW(HKEY_LOCAL_MACHINE, path, L"Confirmed", RRF_RT_REG_DWORD,
                             NULL, &confirmed, &size) == ERROR_FILE_NOT_FOUND &&
                readState(session, &connection) == 1 && connection == WTSActive &&
                WTSGetActiveConsoleSessionId() == session)
            {
                if (!attempted)
                    WTSDisconnectSession(NULL, session, FALSE);
                else
                    WTSLogoffSession(NULL, session, FALSE);
                attempted = TRUE;
                elapsed = retry = 0;
                deadline = 3000;
            }
        }
        Sleep(65);
    }
}
