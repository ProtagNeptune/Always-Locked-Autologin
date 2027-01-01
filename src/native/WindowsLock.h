// SPDX-License-Identifier: GPL-2.0-or-later
// The volatile input readiness key survives watchdog sign-out. The service
// clears it before a new Fast Startup attempt. Never infer ownership from a DWORD.
#define WINLOGON_PATH L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon"
#define LOCK_VALUE L"ForceAutoLockOnLogon"
#define LOCK_RECEIPT L"WindowsLockRequest"
#define RECEIPT_PATH TRIAL_ROOT L"input.ok"
#define LOCK_ACCESS (KEY_QUERY_VALUE | KEY_SET_VALUE | KEY_WOW64_64KEY)

typedef struct
{
    FILETIME stamp;
    DWORD provider;
    DWORD helper;
} LockReceipt;

static LONG lastWrite(HKEY key, FILETIME *stamp)
{
    return RegQueryInfoKeyW(key, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, stamp);
}

typedef struct
{
    const char *event;
    DWORD detail;
} LockCheck;

// A null event means the value and timestamp still match at this instant.
static LockCheck inspectWindowsLock(HKEY key, const FILETIME *expected, BOOL passwordResult)
{
    DWORD value = 0, type = 0, size = sizeof(value);
    FILETIME stamp;
    LONG rc = RegQueryValueExW(key, LOCK_VALUE, NULL, &type, (BYTE *)&value, &size);
    if (rc == ERROR_FILE_NOT_FOUND)
        return (LockCheck){passwordResult ? "native_result_absent" : "native_absent", 1};
    if (rc || type != REG_DWORD || size != sizeof(value) || value != 1)
        return (LockCheck){"native_changed", rc};
    if ((rc = lastWrite(key, &stamp)) != ERROR_SUCCESS)
        return (LockCheck){"native_stamp_error", rc};
    if (CompareFileTime(&stamp, expected))
        return (LockCheck){"native_changed", 0};
    return (LockCheck){0};
}

static LockCheck removeWindowsLock(HKEY key, const FILETIME *expected, BOOL passwordResult)
{
    LockCheck check = inspectWindowsLock(key, expected, passwordResult);
    if (check.event)
        return check;
    return (LockCheck){"native_cleanup", RegDeleteValueW(key, LOCK_VALUE)};
}

static void recordLockCheck(const char *roleName, LockCheck check)
{
    record(roleName, check.event, check.detail);
}
