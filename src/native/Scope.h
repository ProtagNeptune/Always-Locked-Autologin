// SPDX-License-Identifier: GPL-2.0-or-later
// Only the provider marks an automatic session.
#define SESSION_FMT L"SOFTWARE\\HomeRecoveryLab\\Auto%u"

static BOOL markerAbsentError(LONG r)
{
    return r == ERROR_FILE_NOT_FOUND || r == ERROR_PATH_NOT_FOUND || r == ERROR_KEY_DELETED;
}

static LONG sessionMarkerStatus(DWORD session)
{
    WCHAR path[100];
    HKEY key;
    wsprintfW(path, SESSION_FMT, session);
    LONG r = RegOpenKeyExW(HKEY_LOCAL_MACHINE, path, 0, KEY_QUERY_VALUE | KEY_WOW64_64KEY, &key);
    if (!r)
    {
        DWORD cancelled = 0, type = 0, size = sizeof(cancelled);
        LONG cr = RegQueryValueExW(key, L"Cancelled", NULL, &type, (BYTE *)&cancelled, &size);
        RegCloseKey(key);
        if (cr == ERROR_SUCCESS && type == REG_DWORD && size == sizeof(cancelled) && cancelled == 1)
            return ERROR_CANCELLED;
        if (cr != ERROR_SUCCESS && cr != ERROR_FILE_NOT_FOUND)
            return cr;
    }
    return r;
}

static BOOL automaticSession(DWORD session)
{
    LONG r = sessionMarkerStatus(session);
    // An unexpected error must not suppress a lock request.
    return !markerAbsentError(r) && r != ERROR_CANCELLED;
}

static DWORD pendingSession;

static BOOL beginAttempt(DWORD session)
{
    DWORD how = 0;
    WCHAR path[100];
    HKEY key;
    wsprintfW(path, SESSION_FMT, session);
    LONG r = RegCreateKeyExW(HKEY_LOCAL_MACHINE, path, 0, NULL, REG_OPTION_VOLATILE,
                             KEY_SET_VALUE | KEY_WOW64_64KEY, NULL, &key, &how);
    if (r)
    {
        record("Trial", "scope_error", r);
        return FALSE;
    }
    RegCloseKey(key);
    if (how != REG_CREATED_NEW_KEY)
        return FALSE;
    pendingSession = session;
    return TRUE;
}

typedef struct
{
    BOOL attempted;
    LONG deleteError;
    BOOL usedFallback;
    LONG fallbackError;
} MarkerCancel;

static MarkerCancel cancelAttemptQuiet(void)
{
    MarkerCancel res = {0};
    if (!pendingSession)
        return res;
    res.attempted = TRUE;
    WCHAR path[100];
    wsprintfW(path, SESSION_FMT, pendingSession);
    res.deleteError = RegDeleteKeyExW(HKEY_LOCAL_MACHINE, path, KEY_WOW64_64KEY, 0);
    if (!res.deleteError || markerAbsentError(res.deleteError))
    {
        pendingSession = 0;
        return res;
    }
    // If the volatile key cannot be deleted, mark it cancelled so the helpers,
    // logon script and service leave a subsequent manual sign-in unlocked.
    res.usedFallback = TRUE;
    HKEY key;
    res.fallbackError = RegOpenKeyExW(HKEY_LOCAL_MACHINE, path, 0, KEY_SET_VALUE | KEY_WOW64_64KEY, &key);
    if (!res.fallbackError)
    {
        DWORD one = 1;
        res.fallbackError = RegSetValueExW(key, L"Cancelled", 0, REG_DWORD, (const BYTE *)&one, sizeof(one));
        RegCloseKey(key);
    }
    if (!res.fallbackError || markerAbsentError(res.fallbackError))
        pendingSession = 0;
    return res;
}

static void recordMarkerCancel(MarkerCancel res)
{
    if (!res.attempted)
        return;
    record("Trial", "cancel_error", res.deleteError);
    if (res.usedFallback)
        record("Trial", "cancel_fallback", res.fallbackError);
}
