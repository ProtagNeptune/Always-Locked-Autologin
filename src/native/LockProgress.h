// SPDX-License-Identifier: GPL-2.0-or-later
// One instance per helper, updated on its message thread. Windows can
// report a lock before logon, while the vacant session also reads locked.
typedef struct
{
    BOOL signedIn, sawLock, returned;
    DWORD logonTick;
} LockProgress;

static void observeSession(LockProgress *state, DWORD reason, DWORD tick)
{
    if (reason == WTS_SESSION_LOGON && !state->signedIn)
    {
        state->signedIn = TRUE;
        state->logonTick = tick;
    }
    if (reason == WTS_SESSION_LOCK)
        state->sawLock = TRUE;
    if (reason == WTS_SESSION_UNLOCK)
    {
        if (state->signedIn && state->sawLock)
            state->returned = TRUE;
        state->sawLock = FALSE;
    }
}

static BOOL canConfirmLock(const LockProgress *state)
{
    return state->signedIn && state->sawLock && !state->returned;
}

// Release input and stop waiting before sign-in only when the provider
// process that launched this helper has exited without leaving an active
// automatic session marker. Once the marker exists or sign-in arrives,
// Logon UI exiting is normal and must not cut protection short.
static BOOL providerAbandonedBeforeSignIn(const LockProgress *state, BOOL armed, BOOL providerExited,
                                          BOOL hasAutomaticSession)
{
    return !state->signedIn && !armed && providerExited && !hasAutomaticSession;
}
