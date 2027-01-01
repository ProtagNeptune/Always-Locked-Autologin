// SPDX-License-Identifier: GPL-2.0-or-later
// The provider and helper live beside each other in the protected installation
// directory. Never search the current directory or PATH for a sign-in helper.
extern IMAGE_DOS_HEADER __ImageBase;
static LPCWSTR moduleFile(WCHAR *path, LPCWSTR leaf)
{
    DWORD len = GetModuleFileNameW((HMODULE)&__ImageBase, path, MAX_PATH);
    if (!len || len >= MAX_PATH)
        return L"";
    while (len && path[len - 1] != L'\\')
        --len;
    if (!len || len + lstrlenW(leaf) >= MAX_PATH)
        return L"";
    lstrcpyW(path + len, leaf);
    return path;
}
#define FILE_AT(leaf) moduleFile((WCHAR[MAX_PATH]){0}, leaf)
#define INPUT_CANCEL_EVENT L"Local\\HomeRecoveryLab.InputCancel"
#define INPUT_READY_EVENT L"Local\\HomeRecoveryLab.InputReady"
#define LOCK_STOPPING_EVENT L"Local\\HomeRecoveryLab.LockStopping"

static int caseNum(void)
{
    // Keep recovery boots entirely manual, including Safe Mode with Networking.
    if (GetSystemMetrics(SM_CLEANBOOT) != 0)
        return -1;
#ifdef OWNER_TRIAL
    DWORD mode, modeSize = sizeof(mode);
    if (GetFileAttributesW(FILE_AT(L"installed")) == INVALID_FILE_ATTRIBUTES ||
        GetFileAttributesW(FILE_AT(L"journal")) == INVALID_FILE_ATTRIBUTES ||
        RegGetValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\HomeRecoveryLab", L"SignInMode",
                     RRF_RT_REG_DWORD, NULL, &mode, &modeSize) || mode > 2)
        return -1;
#ifndef LAB_OBSERVE_SIGN_IN
    return 1;
#endif
#endif
#if !defined(OWNER_TRIAL) || defined(LAB_OBSERVE_SIGN_IN)
    WCHAR n[64];
    DWORD count = 64;
#ifdef LAB_OBSERVE_SIGN_IN
    LPCWSTR machine = L"DeskTrial";
#else
    LPCWSTR machine = L"HomeLab";
#endif
    if (!GetComputerNameW(n, &count) || lstrcmpiW(n, machine))
        return -1;
    BYTE *b = HeapAlloc(GetProcessHeap(), 0, 65536);
    if (!b)
        return -1;
    DWORD size = GetSystemFirmwareTable(0x52534D42, 0, b, 65536);
    int answer = -1;
    const char tag[] = "QemuLabEB92257";
    for (DWORD i = 0; size <= 65536 && i + sizeof(tag) <= size; i++)
    {
        int j = 0;
        while (j < sizeof(tag) - 1 && b[i + j] == tag[j])
            j++;
        if (j == sizeof(tag) - 1)
        {
            answer = b[i + j] - 48;
            break;
        }
    }
    HeapFree(GetProcessHeap(), 0, b);
    return answer;
#endif
}

// Readiness markers are volatile registry keys, separate from on-disk files.
#define TRIAL_ROOT L"SOFTWARE\\HomeRecoveryLab\\"

static void keyName(WCHAR *key, const WCHAR *path)
{
    lstrcpyW(key, TRIAL_ROOT);
    lstrcatW(key, path);
}

static BOOL exists(LPCWSTR path)
{
    WCHAR name[100];
    HKEY key;
    keyName(name, path);
    LONG rc = RegOpenKeyExW(HKEY_LOCAL_MACHINE, name, 0, KEY_QUERY_VALUE | KEY_WOW64_64KEY, &key);
    if (!rc)
        RegCloseKey(key);
    return rc == ERROR_SUCCESS;
}

static BOOL mark(LPCWSTR path)
{
    WCHAR name[100];
    DWORD created = 0;
    HKEY key;
    keyName(name, path);
    LONG rc = RegCreateKeyExW(HKEY_LOCAL_MACHINE, name, 0, NULL, REG_OPTION_VOLATILE,
                              KEY_QUERY_VALUE | KEY_WOW64_64KEY, NULL, &key, &created);
    if (!rc)
        RegCloseKey(key);
    return !rc && created == REG_CREATED_NEW_KEY;
}

static void recordAt(const char *role, const char *event, DWORD value, SYSTEMTIME t)
{
    char buf[220];
    DWORD wrote;
    int n = wsprintfA(buf, "%02d:%02d:%02d.%03d %s %s=%u pid=%u\r\n", t.wHour, t.wMinute, t.wSecond,
                      t.wMilliseconds, role, event, value, GetCurrentProcessId());
    HANDLE f = CreateFileW(FILE_AT(L"trace.log"), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL,
                           OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (f != INVALID_HANDLE_VALUE)
    {
        WriteFile(f, buf, n, &wrote, NULL);
        CloseHandle(f);
    }
}

static void record(const char *role, const char *event, DWORD value)
{
    SYSTEMTIME t;
    GetLocalTime(&t);
    recordAt(role, event, value, t);
}

static DWORD inputDesk(void)
{
    HDESK d = OpenInputDesktop(0, FALSE, DESKTOP_READOBJECTS);
    if (!d)
        return 9;
    WCHAR s[160];
    DWORD n;
    BOOL ok = GetUserObjectInformationW(d, UOI_NAME, s, sizeof(s), &n);
    CloseDesktop(d);
    return !ok ? 9 : !lstrcmpiW(s, L"Winlogon") ? 0 : !lstrcmpiW(s, L"Default") ? 1 : 2;
}
