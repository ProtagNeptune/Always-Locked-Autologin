// SPDX-License-Identifier: GPL-2.0-or-later
#define DllGetClassObject DeclaredGetClassObject
#define DllCanUnloadNow DeclaredCanUnloadNow
#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <initguid.h>
#include <credentialprovider.h>
#ifdef OWNER_TRIAL
#include <shlobj.h>
#endif
#undef DllGetClassObject
#undef DllCanUnloadNow
DWORD _tls_index;

BOOL WINAPI _DllMainCRTStartup(HINSTANCE i, DWORD reason, LPVOID unused)
{
    return TRUE;
}

#include <ntsecapi.h>
#include <sddl.h>
#include <winsvc.h>
#include "shared.h"
#include "Scope.h"
#include "WindowsLock.h"
#include <wincrypt.h>
typedef ICredentialProviderCredential2 Tile;
typedef ICredentialProvider View;
typedef ICredentialProviderSetUserArray Users;
typedef IClassFactory Factory;
static const GUID cls = {0x9a4f6c37, 0x4699, 0x4d70, {0x82, 0x15, 0x6f, 0x50, 0x97, 0xcd, 0x3f, 0x2a}};
static Tile tile;
static View view;
static Users users;
static Factory factory;
static BOOL offer;
static WCHAR labSid[160];
static WCHAR labUser[257];
static WCHAR localDomain[64];
#ifdef OWNER_TRIAL
#define TILE_LABEL L"Always Locked Autologin"
#define TILE_INFO L"Use Windows sign-in options to sign in manually."
#else
#define TILE_LABEL L"QEMU lock test"
#define TILE_INFO L"No sign-in. Select the Windows password option."
#endif
static LONG hybridGrant;
static DWORD grantedAt;
static HANDLE inputCancel;
static BOOL trialAttempt;

// Keep in sync with Compatibility.cs. Never trust a previous service start
// (Fast Startup can preserve one). Missing or malformed data always denies.
static BOOL versionValues(LPCWSTR path, DWORD *build, DWORD *revision)
{
    WCHAR number[12];
    DWORD size = sizeof(number);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, path, L"CurrentBuild", RRF_RT_REG_SZ,
                     NULL, number, &size) || size < 4 || number[0] == L'0')
        return FALSE;
    *build = 0;
    for (DWORD i = 0; i + 1 < size / sizeof(WCHAR); i++)
    {
        DWORD digit = number[i] - L'0';
        if (digit > 9 || *build > (0x7fffffffU - digit) / 10)
            return FALSE;
        *build = *build * 10 + digit;
    }
    size = sizeof(*revision);
    return !RegGetValueW(HKEY_LOCAL_MACHINE, path, L"UBR", RRF_RT_REG_DWORD, NULL,
                         revision, &size) && *revision <= 0x7fffffffU;
}

static int signInMode(void)
{
    DWORD mode, size = sizeof(mode);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\HomeRecoveryLab", L"SignInMode",
                     RRF_RT_REG_DWORD, NULL, &mode, &size) || mode > 2)
        return -1;
    return (int)mode;
}

static BOOL allowed(int expected)
{
    LPCWSTR config = L"SOFTWARE\\HomeRecoveryLab";
    DWORD build, revision, saved, previous, mode, size = sizeof(mode);
    if (expected < 0 || signInMode() != expected ||
        (GetFileAttributesW(FILE_AT(L"armed")) != INVALID_FILE_ATTRIBUTES) != (expected != 2) ||
        GetFileAttributesW(FILE_AT(L"paused")) != INVALID_FILE_ATTRIBUTES ||
        !versionValues(L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion", &build, &revision) ||
        !versionValues(config, &saved, &previous) ||
        RegGetValueW(HKEY_LOCAL_MACHINE, config, L"UpdateMode", RRF_RT_REG_DWORD, NULL, &mode, &size))
        return FALSE;
    return mode == 2 || (mode <= 3 && build == saved && (mode == 1 || revision == previous));
}

static BOOL canOffer(void)
{
    int mode = signInMode();
    return (mode == 0 || mode == 1) && allowed(mode);
}

// Persist the spent state before opening the password file or blocking input.
// The volatile boot marker has already selected a single caller.
static BOOL consumeTrial(void)
{
    HKEY key;
    DWORD spent = 2;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\HomeRecoveryLab", 0,
                      KEY_QUERY_VALUE | KEY_SET_VALUE | KEY_WOW64_64KEY, &key))
        return FALSE;
    BOOL ok = signInMode() == 1 &&
              !RegSetValueExW(key, L"SignInMode", 0, REG_DWORD, (const BYTE *)&spent, sizeof(spent)) &&
              !RegFlushKey(key);
    RegCloseKey(key);
    return ok && DeleteFileW(FILE_AT(L"armed")) && allowed(2);
}

// Fast Startup can keep used.once alive. A fresh request belongs to this
// console session. Never reuse a previous response or wait on manual unlock.
static BOOL checkHybrid(void)
{
    DWORD sid = 0, created = 0;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &sid) || !sid ||
        sid != WTSGetActiveConsoleSessionId() || automaticSession(sid))
        return FALSE;
    WCHAR name[100];
    HKEY key;
    wsprintfW(name, TRIAL_ROOT L"Check%u", sid);
    if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, name, 0, NULL, REG_OPTION_VOLATILE,
                        KEY_QUERY_VALUE | KEY_WOW64_64KEY, NULL, &key, &created))
        return FALSE;
    if (created != REG_CREATED_NEW_KEY)
    {
        RegCloseKey(key);
        return FALSE;
    }
    DWORD start = GetTickCount(), decision = 0;
    while (GetTickCount() - start < 7000)
    {
        DWORD value = 0, type = 0, size = sizeof(value);
        LONG rc = RegQueryValueExW(key, L"Decision", NULL, &type, (BYTE *)&value, &size);
        if (rc != ERROR_FILE_NOT_FOUND)
        {
            if (!rc && type == REG_DWORD && size == sizeof(value))
                decision = value;
            break;
        }
        Sleep(25);
    }
    RegCloseKey(key);
    RegDeleteKeyExW(HKEY_LOCAL_MACHINE, name, KEY_WOW64_64KEY, 0);
    record("Trial", "hybrid_wait_ms", GetTickCount() - start);
    if (decision != 1 || sid != WTSGetActiveConsoleSessionId() || automaticSession(sid))
        return FALSE;
    grantedAt = GetTickCount();
    InterlockedExchange(&hybridGrant, (LONG)sid);
    return TRUE;
}

static BOOL same(const GUID *a, const GUID *b)
{
    if (!a || !b)
        return FALSE;
    for (int i = 0; i < 16; i++)
        if (((const BYTE *)a)[i] != ((const BYTE *)b)[i])
            return FALSE;
    return TRUE;
}

static BOOL guest(void)
{
    if (GetSystemMetrics(SM_CLEANBOOT) != 0)
        return FALSE;
    DWORD n = ARRAYSIZE(localDomain);
    if (!GetComputerNameW(localDomain, &n))
        return FALSE;
#ifdef OWNER_TRIAL
    if (caseNum() != 1 || !canOffer()) return FALSE;
#else
    if (lstrcmpiW(localDomain, L"HomeLab") != 0) return FALSE;
#endif
    HANDLE f = CreateFileW(FILE_AT(L"TestSid"), GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL);
    if (f == INVALID_HANDLE_VALUE)
        return FALSE;
    DWORD got = 0;
    BOOL ok = ReadFile(f, labSid, sizeof(labSid) - 2, &got, NULL);
    CloseHandle(f);
    if (!ok || got <= 16 || got % 2)
        return FALSE;
    labSid[got / 2] = 0;
    PSID sid;
    if (!ConvertStringSidToSidW(labSid, &sid))
        return FALSE;
    WCHAR domain[64];
    DWORD userLen = ARRAYSIZE(labUser), domainLen = ARRAYSIZE(domain);
    SID_NAME_USE kind;
    ok = LookupAccountSidW(NULL, sid, labUser, &userLen, domain, &domainLen, &kind);
    LocalFree(sid);
    return ok && kind == SidTypeUser && !lstrcmpiW(localDomain, domain);
}

// A volatile "ready" key can outlive a terminated service. Check the
// service process as well, including immediately before submission.
static BOOL watchRunning(void)
{
    SC_HANDLE scm = OpenSCManagerW(NULL, NULL, SC_MANAGER_CONNECT);
    if (!scm)
        return FALSE;
    SC_HANDLE service = OpenServiceW(scm, L"BenchWatch", SERVICE_QUERY_STATUS);
    CloseServiceHandle(scm);
    if (!service)
        return FALSE;
    SERVICE_STATUS_PROCESS status;
    DWORD bytes;
    BOOL ok = QueryServiceStatusEx(service, SC_STATUS_PROCESS_INFO, (LPBYTE)&status, sizeof(status), &bytes);
    CloseServiceHandle(service);
    DWORD pid = 0, size = sizeof(pid);
    return ok && status.dwCurrentState == SERVICE_RUNNING && status.dwProcessId != 0 &&
           !RegGetValueW(HKEY_LOCAL_MACHINE, TRIAL_ROOT L"service.ok", L"Process",
                         RRF_RT_REG_DWORD | RRF_SUBKEY_WOW6464KEY, NULL, &pid, &size) &&
           pid == status.dwProcessId;
}

static BOOL checkWatch(DWORD timeout)
{
    GUID token;
    WCHAR request[40], reply[41];
    HKEY key;
    if (!watchRunning() || FAILED(CoCreateGuid(&token)) || !StringFromGUID2(&token, request, 40) ||
        RegOpenKeyExW(HKEY_LOCAL_MACHINE, TRIAL_ROOT L"service.ok", 0,
                      KEY_QUERY_VALUE | KEY_SET_VALUE | KEY_WOW64_64KEY, &key))
        return FALSE;
    BOOL ok = FALSE;
    DWORD start = GetTickCount();
    if (!RegSetValueExW(key, L"Request", 0, REG_SZ, (const BYTE *)request,
                        (lstrlenW(request) + 1) * sizeof(WCHAR)))
    {
        while (GetTickCount() - start < timeout)
        {
            DWORD size = sizeof(reply);
            if (!RegGetValueW(key, NULL, L"Reply", RRF_RT_REG_SZ, NULL, reply, &size))
            {
                if (!lstrcmpW(request, reply))
                {
                    ok = watchRunning();
                    break;
                }
                if (*reply == L'!' && !lstrcmpW(request, reply + 1))
                    break;
            }
            Sleep(20);
        }
    }
    RegCloseKey(key);
    record("Trial", "watch_ok", ok);
    return ok;
}

static void note(const char *event, DWORD value)
{
#ifndef OWNER_TRIAL
    SYSTEMTIME t;
    GetLocalTime(&t);
    char s[240];
    DWORD written;
    int n = wsprintfA(s, "%04d-%02d-%02dT%02d:%02d:%02d.%03d CP %s value=%u pid=%u\r\n", t.wYear, t.wMonth,
                      t.wDay, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds, event, value,
                      GetCurrentProcessId());
    if (n < 1 || n >= 235)
        return;
    HANDLE h = CreateFileW(FILE_AT(L"provider.log"), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL,
                           OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE)
        return;
    WriteFile(h, s, n, &written, NULL);
    CloseHandle(h);
#endif
}

static HRESULT copystr(LPCWSTR s, LPWSTR *out)
{
    if (!out)
        return E_POINTER;
    *out = CoTaskMemAlloc((lstrlenW(s) + 1) * sizeof(WCHAR));
    if (!*out)
        return E_OUTOFMEMORY;
    lstrcpyW(*out, s);
    return S_OK;
}

// Static objects with process lifetime.
#define STATIC_REF(Type)                                                                                     \
    static ULONG WINAPI add##Type(Type *x)                                                                   \
    {                                                                                                        \
        return 2;                                                                                            \
    }                                                                                                        \
    static ULONG WINAPI drop##Type(Type *x)                                                                  \
    {                                                                                                        \
        return 1;                                                                                            \
    }
STATIC_REF(Tile)
STATIC_REF(View)
STATIC_REF(Users)
STATIC_REF(Factory)

static HRESULT WINAPI tileQuery(Tile *x, REFIID id, void **out)
{
    if (!out)
        return E_POINTER;
    *out = NULL;
    if (!same(id, &IID_IUnknown) && !same(id, &IID_ICredentialProviderCredential) &&
        !same(id, &IID_ICredentialProviderCredential2))
        return E_NOINTERFACE;
    *out = &tile;
    return S_OK;
}

static HRESULT WINAPI tileAdv(Tile *x, ICredentialProviderCredentialEvents *events)
{
    note("TileAdvise", 0);
    return S_OK;
}

static HRESULT WINAPI tileEnd(Tile *x)
{
    note("TileUnAdvise", 0);
    return S_OK;
}

static HRESULT WINAPI selected(Tile *x, BOOL *automatic)
{
    *automatic = FALSE;
    note("Selected", 0);
    return S_OK;
}

static HRESULT WINAPI deselected(Tile *x)
{
    note("Deselected", 0);
    return S_OK;
}

static HRESULT WINAPI field(Tile *x, DWORD i, CREDENTIAL_PROVIDER_FIELD_STATE *s,
                            CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE *f)
{
    *s = CPFS_DISPLAY_IN_BOTH;
    *f = CPFIS_NONE;
    return i <= 1 ? S_OK : E_INVALIDARG;
}

static HRESULT WINAPI label(Tile *x, DWORD i, LPWSTR *out)
{
    return copystr(i == 0 ? TILE_LABEL : TILE_INFO, out);
}

static HRESULT WINAPI bmp(Tile *x, DWORD i, HBITMAP *b)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI check(Tile *x, DWORD i, BOOL *b, LPWSTR *s)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI submit(Tile *x, DWORD i, DWORD *p)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI combo(Tile *x, DWORD i, DWORD *b, DWORD *p)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI item(Tile *x, DWORD i, DWORD b, LPWSTR *p)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI noedit(Tile *x, DWORD i, LPCWSTR s)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI nocheck(Tile *x, DWORD i, BOOL b)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI noitem(Tile *x, DWORD i, DWORD b)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI nolink(Tile *x, DWORD i)
{
    return E_NOTIMPL;
}

static void testValue(UNICODE_STRING *u, BYTE *buf, ULONG *at, LPCWSTR value)
{
    u->Length = u->MaximumLength = (USHORT)(lstrlenW(value) * 2);
    u->Buffer = (PWSTR)(ULONG_PTR)(*at);
    for (int j = 0; j < u->Length; j++)
        buf[*at + j] = ((BYTE *)value)[j];
    *at += u->Length;
}

static LPCWSTR passwordFile(WCHAR *path)
{
#ifdef OWNER_TRIAL
    // Resolve the same machine folder as SpecialFolder.CommonApplicationData.
    static const WCHAR folder[] = L"\\Always Locked Autologin";
    static const WCHAR leaf[] = L"\\seat.bin";
    if (SHGetFolderPathW(NULL, CSIDL_COMMON_APPDATA, NULL, SHGFP_TYPE_CURRENT, path) != S_OK ||
        !path[0] || path[0] == L'\\' ||
        lstrlenW(path) + ARRAYSIZE(folder) + ARRAYSIZE(leaf) > MAX_PATH ||
        (GetFileAttributesW(path) & FILE_ATTRIBUTE_REPARSE_POINT))
        return NULL;
    lstrcatW(path, folder);
    if (GetFileAttributesW(path) & FILE_ATTRIBUTE_REPARSE_POINT)
        return NULL;
    return lstrcatW(path, leaf);
#else
    return moduleFile(path, L"Store\\seat.bin");
#endif
}

// Read the encrypted password before blocking input. Never prompt for DPAPI UI.
static BOOL packLabPassword(UNICODE_STRING *password, BYTE *buf, ULONG *at)
{
    WCHAR path[MAX_PATH];
    LPCWSTR name = passwordFile(path);
    if (!name)
        return FALSE;
    HANDLE file = CreateFileW(name, GENERIC_READ, FILE_SHARE_READ, NULL,
                              OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, NULL);
    if (file == INVALID_HANDLE_VALUE)
        return FALSE;
    BYTE data[2048];
    DWORD got = 0;
    BOOL ok = ReadFile(file, data, sizeof(data), &got, NULL);
    CloseHandle(file);
    if (!ok || !got || got == sizeof(data))
        return FALSE;
    DATA_BLOB input = {got, data}, output = {0};
    DATA_BLOB sid = {(DWORD)lstrlenW(labSid) * sizeof(WCHAR), (BYTE *)labSid};
    if (!CryptUnprotectData(&input, NULL, &sid, NULL, NULL, CRYPTPROTECT_UI_FORBIDDEN, &output))
        return FALSE;
    ok = output.cbData > 0 && output.cbData <= 256 * sizeof(WCHAR) && !(output.cbData % 2);
    for (DWORD i = 0; ok && i < output.cbData; i += 2)
        ok = output.pbData[i] != 0 || output.pbData[i + 1] != 0;
    if (ok)
    {
        password->Length = password->MaximumLength = (USHORT)output.cbData;
        password->Buffer = (PWSTR)(ULONG_PTR)(*at);
        for (DWORD i = 0; i < output.cbData; i++)
            buf[(*at)++] = output.pbData[i];
    }
    SecureZeroMemory(output.pbData, output.cbData);
    LocalFree(output.pbData);
    return ok;
}

// Only the thread that blocked input can release it. Keep a session-local
// event alive until Logon UI reports the outcome of this one submission.
static void finishInputAttempt(BOOL cancelled)
{
    HANDLE event = InterlockedExchangePointer(&inputCancel, NULL);
    if (!event)
        return;
    if (cancelled && !SetEvent(event))
        record("Trial", "cancel_input_error", GetLastError());
    CloseHandle(event);
}

static DWORD inputHelper;
static BOOL startHelpers(void)
{
    HANDLE event = CreateEventW(NULL, TRUE, FALSE, INPUT_CANCEL_EVENT);
    if (!event)
        return FALSE;
    // Never attach to a signal left over from another attempt.
    if (GetLastError() == ERROR_ALREADY_EXISTS)
    {
        CloseHandle(event);
        return FALSE;
    }
    inputCancel = event;
    // The third process samples desktop state for the lab experiments.
    // The Windows build only starts the two lock helpers and the input helper.
    static const struct { WCHAR role; LPCWSTR ready; } helpers[] = {
        {L'1', L"a.ok"}, {L'2', L"b.ok"},
#ifndef OWNER_TRIAL
        {L'3', L"c.ok"},
#endif
        {L'4', L"input.ok"}
    };
    for (DWORD j = 0; j < ARRAYSIZE(helpers); j++)
    {
        WCHAR cmd[] = L"Helper.exe 1";
        cmd[lstrlenW(cmd) - 1] = helpers[j].role;
        STARTUPINFOW si = {0};
        si.cb = sizeof(si);
        PROCESS_INFORMATION pi = {0};
        if (!CreateProcessW(FILE_AT(L"Helper.exe"), cmd, NULL, NULL, FALSE, CREATE_NO_WINDOW, NULL, NULL, &si,
                            &pi))
        {
            record("Trial", "creation_error", GetLastError());
            return FALSE;
        }
        if (helpers[j].role == L'4')
            inputHelper = pi.dwProcessId;
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
    for (int i = 0; i < 250; i++)
    {
        DWORD j = 0;
        while (j < ARRAYSIZE(helpers) && exists(helpers[j].ready))
            j++;
        if (j == ARRAYSIZE(helpers))
            return TRUE;
        Sleep(20);
    }
    record("Trial", "helper_timeout", 1);
    return FALSE;
}

// Winlogon may consume this undocumented machine-wide hint during sign-in.
// Serialise the handle and its timestamp as a pair across provider callbacks.
static SRWLOCK requestGuard = SRWLOCK_INIT;
static HKEY lockKey, receiptKey;
static FILETIME lockStamp;
static SYSTEMTIME submittedAt;
static LONG submissionPending;

static void clearRequest(BOOL passwordResult)
{
    LockCheck check = {0};
    if (lockKey)
    {
        check = removeWindowsLock(lockKey, &lockStamp, passwordResult);
        RegDeleteValueW(receiptKey, LOCK_RECEIPT);
        RegCloseKey(receiptKey);
        RegCloseKey(lockKey);
        lockKey = receiptKey = NULL;
    }
    // Preserve trace order without putting a file write before registry cleanup.
    if (passwordResult && InterlockedExchange(&submissionPending, 0))
        recordAt("Trial", "submitted", 1, submittedAt);
    if (check.event)
        recordLockCheck("Trial", check);
}

static void finishWindowsLock(BOOL passwordResult)
{
    AcquireSRWLockExclusive(&requestGuard);
    clearRequest(passwordResult);
    ReleaseSRWLockExclusive(&requestGuard);
}

static void requestWindowsLock(void)
{
    AcquireSRWLockExclusive(&requestGuard);
    clearRequest(FALSE);
    HKEY key = NULL, readiness = NULL;
    LONG rc = RegOpenKeyExW(HKEY_LOCAL_MACHINE, RECEIPT_PATH, 0, LOCK_ACCESS, &readiness);
    if (!rc)
        rc = RegOpenKeyExW(HKEY_LOCAL_MACHINE, WINLOGON_PATH, 0, LOCK_ACCESS, &key);
    // Check access to the timestamp before changing anything.
    if (!rc)
        rc = lastWrite(key, &lockStamp);
    if (rc)
    {
        record("Trial", "native_open_error", rc);
        goto done;
    }
    rc = RegQueryValueExW(key, LOCK_VALUE, NULL, NULL, NULL, NULL);
    if (rc != ERROR_FILE_NOT_FOUND)
    {
        record("Trial", "native_skip", rc);
        goto done;
    }
    DWORD one = 1;
    rc = RegSetValueExW(key, LOCK_VALUE, 0, REG_DWORD, (BYTE *)&one, sizeof(one));
    if (rc)
    {
        record("Trial", "native_error", rc);
        goto done;
    }
    // A matching DWORD alone cannot identify our write. Retry once, then
    // report the unresolved request rather than deleting an unowned value.
    rc = lastWrite(key, &lockStamp);
    if (rc)
        rc = lastWrite(key, &lockStamp);
    if (rc)
    {
        record("Trial", "native_stamp_error", rc);
        goto done;
    }
    LockReceipt receipt = {lockStamp, GetCurrentProcessId(), inputHelper};
    rc = RegSetValueExW(readiness, LOCK_RECEIPT, 0, REG_BINARY, (BYTE *)&receipt, sizeof(receipt));
    if (rc)
    {
        recordLockCheck("Trial", removeWindowsLock(key, &lockStamp, FALSE));
        record("Trial", "native_receipt_error", rc);
        goto done;
    }
    lockKey = key;
    receiptKey = readiness;
    key = readiness = NULL;
    record("Trial", "native_requested", 1);
done:
    if (readiness)
        RegCloseKey(readiness);
    if (key)
        RegCloseKey(key);
    ReleaseSRWLockExclusive(&requestGuard);
}

static HRESULT prepareSignIn(int expected, CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION *out)
{
    for (int j = 0; j < 320 && !watchRunning(); j++)
        Sleep(25);
    if (!allowed(expected) || !checkWatch(3500))
    {
        record("Trial", "service_timeout", 1);
        return S_OK;
    }
    HANDLE lsa = 0;
    LSA_STRING package = {9, 10, "Negotiate"};
    ULONG id = 0;
    if (LsaConnectUntrusted(&lsa) != 0)
        return S_OK;
    NTSTATUS code = LsaLookupAuthenticationPackage(lsa, &package, &id);
    LsaDeregisterLogonProcess(lsa);
    if (code)
    {
        record("Trial", "package_error", code);
        return S_OK;
    }
    ULONG at = sizeof(KERB_INTERACTIVE_UNLOCK_LOGON);
    ULONG capacity = at + sizeof(localDomain) + sizeof(labUser) + 256 * sizeof(WCHAR);
    BYTE *buf = (BYTE *)CoTaskMemAlloc(capacity);
    if (!buf)
        return E_OUTOFMEMORY;
    for (ULONG j = 0; j < capacity; j++)
        buf[j] = 0;
    KERB_INTERACTIVE_UNLOCK_LOGON *k = (void *)buf;
    k->Logon.MessageType = KerbInteractiveLogon;
    testValue(&k->Logon.LogonDomainName, buf, &at, localDomain);
    testValue(&k->Logon.UserName, buf, &at, labUser);
    BOOL ready = packLabPassword(&k->Logon.Password, buf, &at);
    record("Trial", "vault_ready", ready);
    if (!ready || !watchRunning() || !allowed(expected) || !startHelpers() || !checkWatch(1800) ||
        !allowed(expected))
    {
        finishInputAttempt(TRUE);
        SecureZeroMemory(buf, at);
        CoTaskMemFree(buf);
        record("Trial", "cancelled", 1);
        return S_OK;
    }
    out->clsidCredentialProvider = cls;
    out->ulAuthenticationPackage = id;
    out->cbSerialization = at;
    out->rgbSerialization = buf;
    return S_OK;
}

static HRESULT WINAPI serializeLabSignIn(Tile *x, CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE *response,
                                         CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION *out, LPWSTR *msg,
                                         CREDENTIAL_PROVIDER_STATUS_ICON *icon)
{
    if (!response || !out)
        return E_POINTER;
    *response = CPGSR_NO_CREDENTIAL_FINISHED;
    *out = (CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION){0};
    if (msg)
        *msg = NULL;
    if (icon)
        *icon = CPSI_NONE;
    int mode = signInMode();
    if (!offer || caseNum() != 1 || (mode != 0 && mode != 1) || !allowed(mode))
        return S_OK;
    offer = FALSE;
    DWORD granted = (DWORD)InterlockedExchange(&hybridGrant, 0);
    if (granted)
    {
        if (GetTickCount() - grantedAt >= 7000 || WTSGetActiveConsoleSessionId() != granted ||
            automaticSession(granted))
            return S_OK;
    }
    else if (!mark(L"used.once"))
        return S_OK;
    record("Trial", "once", 1);
    trialAttempt = mode == 1;
    if (trialAttempt)
    {
        if (!consumeTrial())
        {
            record("Trial", "consume_error", 1);
            return S_OK;
        }
        record("Trial", "spent", 1);
    }
    CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION prepared = {0};
    HRESULT hr = prepareSignIn(trialAttempt ? 2 : 0, &prepared);
    if (trialAttempt)
    {
        WCHAR path[MAX_PATH];
        LPCWSTR name = passwordFile(path);
        BOOL removed = name && (DeleteFileW(name) || GetLastError() == ERROR_FILE_NOT_FOUND);
        record("Trial", "forgotten", removed);
    }
    if (!prepared.rgbSerialization)
        return hr;

    // The helpers, logon script and watchdog all treat this marker as
    // authority to lock. A provider exit during setup must leave it absent.
    DWORD session = 0;
    if (ProcessIdToSessionId(GetCurrentProcessId(), &session) && session && !automaticSession(session))
    {
        requestWindowsLock();
        if (beginAttempt(session))
        {
            *out = prepared;
            *response = CPGSR_RETURN_CREDENTIAL_FINISHED;
            // After publishing the marker, return without waiting on the trace file.
            GetLocalTime(&submittedAt);
            InterlockedExchange(&submissionPending, 1);
            return S_OK;
        }
        finishWindowsLock(FALSE);
    }
    finishInputAttempt(TRUE);
    SecureZeroMemory(prepared.rgbSerialization, prepared.cbSerialization);
    CoTaskMemFree(prepared.rgbSerialization);
    record("Trial", "cancelled", 1);
    return S_OK;
}

static HRESULT WINAPI result(Tile *x, NTSTATUS a, NTSTATUS b, LPWSTR *s, CREDENTIAL_PROVIDER_STATUS_ICON *i)
{
    finishWindowsLock(TRUE);
    if (s)
        *s = NULL;
    if (i)
        *i = CPSI_NONE;
    if (a < 0)
    {
        cancelAttempt();
        finishInputAttempt(TRUE);
        if (!trialAttempt &&
            !MoveFileExW(FILE_AT(L"armed"), FILE_AT(L"rejected"), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)
            && !DeleteFileW(FILE_AT(L"armed")))
            record("Trial", "pause_error", GetLastError());
    }
    record("Trial", "status", (DWORD)a);
    finishInputAttempt(FALSE);
    return S_OK;
}

static HRESULT WINAPI getSid(Tile *x, LPWSTR *out)
{
    return copystr(labSid, out);
}

static ICredentialProviderCredential2Vtbl tv = {tileQuery,
                                                addTile,
                                                dropTile,
                                                tileAdv,
                                                tileEnd,
                                                selected,
                                                deselected,
                                                field,
                                                label,
                                                bmp,
                                                check,
                                                submit,
                                                combo,
                                                item,
                                                noedit,
                                                nocheck,
                                                noitem,
                                                nolink,
                                                serializeLabSignIn,
                                                result,
                                                getSid};
static Tile tile = {&tv};

static HRESULT WINAPI viewQuery(View *x, REFIID id, void **out)
{
    if (!out)
        return E_POINTER;
    *out = NULL;
    if (same(id, &IID_IUnknown) || same(id, &IID_ICredentialProvider))
        *out = &view;
    else if (same(id, &IID_ICredentialProviderSetUserArray))
        *out = &users;
    return *out ? S_OK : E_NOINTERFACE;
}

static HRESULT WINAPI userQuery(Users *x, REFIID id, void **out)
{
    return viewQuery(&view, id, out);
}

static HRESULT WINAPI setUsers(Users *x, ICredentialProviderUserArray *a)
{
    note("SetUserArray", 0);
    return S_OK;
}

static ICredentialProviderSetUserArrayVtbl uv = {userQuery, addUsers, dropUsers, setUsers};
static Users users = {&uv};

static HRESULT WINAPI scenario(View *x, CREDENTIAL_PROVIDER_USAGE_SCENARIO s, DWORD flags)
{
    finishWindowsLock(FALSE);
    if (s != CPUS_LOGON)
        return E_NOTIMPL;
    note("SetUsageScenario", s);
    offer = FALSE;
    InterlockedExchange(&hybridGrant, 0);
    return S_OK;
}

static HRESULT WINAPI ignore(View *x, const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION *unused)
{
    return E_NOTIMPL;
}

static HRESULT WINAPI advise(View *x, ICredentialProviderEvents *e, UINT_PTR c)
{
    note("Advise", 0);
    return S_OK;
}

static HRESULT WINAPI unadvise(View *x)
{
    note("UnAdvise", 0);
    return S_OK;
}

static HRESULT WINAPI fields(View *x, DWORD *n)
{
    *n = 2;
    return S_OK;
}

static HRESULT WINAPI describe(View *x, DWORD i, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR **out)
{
    if (i > 1)
        return E_INVALIDARG;
    CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR *d = CoTaskMemAlloc(sizeof(*d));
    if (!d)
        return E_OUTOFMEMORY;
    *d = (CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR){0};
    d->dwFieldID = i;
    d->cpft = i ? CPFT_SMALL_TEXT : CPFT_LARGE_TEXT;
    HRESULT hr = copystr(i ? L"Information" : TILE_LABEL, &d->pszLabel);
    if (FAILED(hr))
    {
        CoTaskMemFree(d);
        return hr;
    }
    *out = d;
    return S_OK;
}

static HRESULT WINAPI count(View *x, DWORD *n, DWORD *index, BOOL *automatic)
{
    int c = caseNum();
    offer = c == 1 && canOffer() &&
            (!exists(L"used.once") || hybridGrant || checkHybrid());
    if (c > 0)
        record("Trial", "offer", offer);
    *n = offer ? 1 : 0;
    *index = offer ? 0 : CREDENTIAL_PROVIDER_NO_DEFAULT;
    *automatic = offer;
    note("GetCredentialCount_auto", *automatic);
    return S_OK;
}

static HRESULT WINAPI at(View *x, DWORD i, ICredentialProviderCredential **out)
{
    *out = NULL;
    if (i || !offer)
        return E_INVALIDARG;
    *out = (ICredentialProviderCredential *)&tile;
    note("GetCredentialAt", 0);
    return S_OK;
}

static ICredentialProviderVtbl vv = {viewQuery, addView, dropView, scenario, ignore, advise,
                                     unadvise,  fields,  describe, count,    at};
static View view = {&vv};

static HRESULT WINAPI factQuery(Factory *x, REFIID id, void **out)
{
    if (!out)
        return E_POINTER;
    *out = NULL;
    if (!same(id, &IID_IUnknown) && !same(id, &IID_IClassFactory))
        return E_NOINTERFACE;
    *out = &factory;
    return S_OK;
}

static HRESULT WINAPI create(Factory *x, IUnknown *outer, REFIID id, void **out)
{
    if (outer)
        return CLASS_E_NOAGGREGATION;
    return viewQuery(&view, id, out);
}

static HRESULT WINAPI keep(Factory *x, BOOL b)
{
    return S_OK;
}

static IClassFactoryVtbl fv = {factQuery, addFactory, dropFactory, create, keep};
static Factory factory = {&fv};

__declspec(dllexport) HRESULT WINAPI DllGetClassObject(REFCLSID c, REFIID id, void **out)
{
    if (!same(c, &cls) || !guest())
        return CLASS_E_CLASSNOTAVAILABLE;
    return factQuery(&factory, id, out);
}

__declspec(dllexport) HRESULT WINAPI DllCanUnloadNow(void)
{
    return S_FALSE;
}
