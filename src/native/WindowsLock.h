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

static void removeWindowsLock(HKEY key, const FILETIME *expected, const char *roleName, BOOL passwordResult)
{
    DWORD value = 0, type = 0, size = sizeof(value);
    FILETIME stamp;
    LONG rc = RegQueryValueExW(key, LOCK_VALUE, NULL, &type, (BYTE *)&value, &size);
    if (rc == ERROR_FILE_NOT_FOUND)
        record(roleName, passwordResult ? "native_result_absent" : "native_absent", 1);
    else if (rc || type != REG_DWORD || size != sizeof(value) || value != 1)
        record(roleName, "native_changed", rc);
    else if ((rc = lastWrite(key, &stamp)) != ERROR_SUCCESS)
        record(roleName, "native_stamp_error", rc);
    else if (CompareFileTime(&stamp, expected))
        record(roleName, "native_changed", 0);
    else
        record(roleName, "native_cleanup", RegDeleteValueW(key, LOCK_VALUE));
}
