// SPDX-License-Identifier: GPL-2.0-or-later
// Offline decisions only. No sign-in APIs, clocks or Windows settings.
typedef unsigned long long ULONGLONG;
typedef unsigned int DWORD;
typedef int BOOL;
#define WAIT_OBJECT_0 0u
#define WAIT_TIMEOUT 258u
#define WAIT_FAILED 0xffffffffu
#include "../src/native/Approval.h"
#define TRUE 1
#define FALSE 0
#define WTS_SESSION_LOGON 5u
#define WTS_SESSION_LOCK 7u
#define WTS_SESSION_UNLOCK 8u
#include "../src/native/LockProgress.h"

int main(void)
{
    const ULONGLONG start = 0xffffff80ULL;
    if (withinCheckWindow(0, 1, FINAL_CHECK_MS) || withinCheckWindow(start, start - 1, FINAL_CHECK_MS))
        return 1;
    if (!withinCheckWindow(start, start, FINAL_CHECK_MS) ||
        !withinCheckWindow(start, start + 1799, FINAL_CHECK_MS))
        return 2;
    if (withinCheckWindow(start, start + 1800, FINAL_CHECK_MS) ||
        withinCheckWindow(start, start + 0x100000001ULL, FINAL_CHECK_MS))
        return 3;
    if (!withinCheckWindow(start, start + 3499, 3500) || withinCheckWindow(start, start + 3500, 3500))
        return 4;
    if (!handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 0) ||
        handoffReady(1, 2, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 0) ||
        handoffReady(1, 0xffffffffu, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 0) ||
        handoffReady(0, 0, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 0))
        return 5;
    // Withdrawal, service exit or any helper exit, including the lab observer.
    for (DWORD i = 0; i < 6; i++)
        if (handoffReady(1, 1, WAIT_OBJECT_0 + i, WAIT_OBJECT_0, 1, 0, 0))
            return 6;
    if (handoffReady(1, 1, WAIT_FAILED, WAIT_OBJECT_0, 1, 0, 0) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_FAILED, 1, 0, 0) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_TIMEOUT, 1, 0, 0))
        return 7;
    // Missing or changed request, Default, other or unreadable desktop.
    if (handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 0, 0, 0) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 1, 0) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 2, 0) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 9, 0))
        return 8;
    LockProgress early = {0}, normal = {0};
    observeSession(&early, WTS_SESSION_LOCK, 1);
    observeSession(&early, WTS_SESSION_LOCK, 2);
    if (canConfirmLock(&early) || early.signedIn || early.returned)
        return 9;
    // An intervening unlock invalidates a lock from the vacant console.
    LockProgress stale = early;
    observeSession(&stale, WTS_SESSION_UNLOCK, 3);
    observeSession(&stale, WTS_SESSION_LOGON, 4);
    if (canConfirmLock(&stale) || stale.returned)
        return 10;
    // A real logon at tick zero still starts the post-logon phase.
    observeSession(&early, WTS_SESSION_LOGON, 0);
    observeSession(&early, WTS_SESSION_LOGON, 12);
    if (!canConfirmLock(&early) || early.logonTick != 0)
        return 11;
    observeSession(&normal, WTS_SESSION_LOGON, 1);
    if (canConfirmLock(&normal))
        return 12;
    observeSession(&normal, WTS_SESSION_LOCK, 2);
    if (!canConfirmLock(&normal))
        return 13;
    // A rapid unlock can arrive in the same message batch as the lock.
    observeSession(&normal, WTS_SESSION_UNLOCK, 3);
    observeSession(&normal, WTS_SESSION_LOCK, 4);
    if (!normal.returned || canConfirmLock(&normal))
        return 14;
    // Missing key, missing path, access denied, deleted key, cancelled marker and unexpected lookup error.
    if (handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 2) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 3) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 5) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 1018) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 1223) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0, 0xffffffffu))
        return 15;
    // Provider exit before sign-in releases only when no automatic session marker exists.
    LockProgress beforeLogon = {0};
    if (!providerAbandonedBeforeSignIn(&beforeLogon, FALSE, TRUE, FALSE))
        return 16;
    if (providerAbandonedBeforeSignIn(&beforeLogon, FALSE, FALSE, FALSE) ||
        providerAbandonedBeforeSignIn(&beforeLogon, TRUE, TRUE, FALSE) ||
        providerAbandonedBeforeSignIn(&beforeLogon, FALSE, TRUE, TRUE) ||
        providerAbandonedBeforeSignIn(&normal, FALSE, TRUE, FALSE))
        return 17;
    return 0;
}
