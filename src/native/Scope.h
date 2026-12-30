// Only the provider marks an automatic session.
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
    if (how != REG_CREATED_NEW_KEY)
    {
        RegCloseKey(key);
        return FALSE;
    }
    // Let the watchdog distinguish an abandoned submission from an accepted
    // password. A provider process can disappear without ReportResult.
    DWORD pid = GetCurrentProcessId();
    r = RegSetValueExW(key, L"SubmittingProcess", 0, REG_DWORD, (BYTE *)&pid, sizeof(pid));
    RegCloseKey(key);
    if (r)
    {
        RegDeleteKeyExW(HKEY_LOCAL_MACHINE, path, KEY_WOW64_64KEY, 0);
        return FALSE;
    }
    pendingSession = session;
    record("Trial", "armed_sid", session);
    return TRUE;
}

static void acceptedAttempt(void)
{
    if (!pendingSession)
        return;
    WCHAR path[100];
    HKEY key;
    wsprintfW(path, SESSION_FMT, pendingSession);
    if (!RegOpenKeyExW(HKEY_LOCAL_MACHINE, path, 0, KEY_SET_VALUE | KEY_WOW64_64KEY, &key))
    {
        RegDeleteValueW(key, L"SubmittingProcess");
        RegCloseKey(key);
    }
    pendingSession = 0;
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
