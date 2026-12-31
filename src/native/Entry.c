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
    BOOL attempted = FALSE;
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
        // The watchdog may be down. A disconnected, locked session is
        // independently observable even before the next retry deadline.
        if (current == 0 && (connection == WTSDisconnected ||
                             (result == ERROR_SUCCESS && confirmed == 1)))
            ExitProcess(0);
        if (connection == WTSDisconnected)
            attempted = FALSE;
        BOOL exposed = current == 1 && connection == WTSActive && WTSGetActiveConsoleSessionId() == session;
        if (exposed && elapsed >= retry)
        {
            LockWorkStation();
            retry = elapsed + 1000;
        }
        // Backstop a stopped service. Never sign out a disconnected session
        // while Windows is still updating the lock flag.
        if (elapsed >= (attempted ? 3000u : 20000u))
        {
            if (exposed && result == ERROR_FILE_NOT_FOUND && automaticSession(session) &&
                readState(session, &connection) == 1 && connection == WTSActive &&
                WTSGetActiveConsoleSessionId() == session)
            {
                if (!attempted)
                    WTSDisconnectSession(NULL, session, FALSE);
                else
                    WTSLogoffSession(NULL, session, FALSE);
                attempted = TRUE;
                elapsed = retry = 0;
            }
        }
        Sleep(65);
    }
}
