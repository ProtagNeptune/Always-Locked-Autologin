// SPDX-License-Identifier: GPL-2.0-or-later
// Only the provider marks an automatic session.
#define SESSION_FMT L"SOFTWARE\\HomeRecoveryLab\\Auto%u"

static LONG sessionMarkerStatus(DWORD session)
{
    WCHAR path[100];
    HKEY key;
    wsprintfW(path, SESSION_FMT, session);
    LONG r = RegOpenKeyExW(HKEY_LOCAL_MACHINE, path, 0, KEY_QUERY_VALUE | KEY_WOW64_64KEY, &key);
    if (!r)
        RegCloseKey(key);
    return r;
}

static BOOL automaticSession(DWORD session)
{
    LONG r = sessionMarkerStatus(session);
    // An unexpected error must not suppress a lock request.
    return r != ERROR_FILE_NOT_FOUND && r != ERROR_PATH_NOT_FOUND;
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

static void cancelAttempt(void)
{
    if (!pendingSession)
        return;
    WCHAR path[100];
    wsprintfW(path, SESSION_FMT, pendingSession);
    LONG r = RegDeleteKeyExW(HKEY_LOCAL_MACHINE, path, KEY_WOW64_64KEY, 0);
    record("Trial", "cancel_error", r);
    if (!r)
        pendingSession = 0;
}
