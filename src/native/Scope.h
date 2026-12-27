// QEMU HomeLab only. Only the provider can mark an automatic session.
#define SESSION_FMT L"SOFTWARE\\HomeRecoveryLab\\Auto%u"

static BOOL automaticSession(DWORD session)
{
    WCHAR path[100];
    HKEY key;
    wsprintfW(path, SESSION_FMT, session);
    LONG r = RegOpenKeyExW(HKEY_LOCAL_MACHINE, path, 0, KEY_QUERY_VALUE | KEY_WOW64_64KEY, &key);
    if (!r)
        RegCloseKey(key);
    // An unexpected error must not suppress a lock request.
    return r != ERROR_FILE_NOT_FOUND && r != ERROR_PATH_NOT_FOUND;
}

static DWORD pendingSession;

static BOOL beginAttempt(void)
{
    DWORD session = 0, how = 0;
    WCHAR path[100];
    HKEY key;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &session) || !session)
        return FALSE;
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
    record("Trial", "armed_sid", session);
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
