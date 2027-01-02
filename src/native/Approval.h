// SPDX-License-Identifier: GPL-2.0-or-later
// The provider must not restart the clock when it receives a service reply.
#define FINAL_CHECK_MS 1800u

static BOOL withinCheckWindow(ULONGLONG start, ULONGLONG now, DWORD timeout)
{
    return start != 0 && now >= start && now - start < timeout;
}

// All stop signals and process exits must be absent. Readiness is a
// positive signal. A failed wait cannot satisfy either condition.
static BOOL handoffReady(DWORD session, DWORD console, DWORD stop, DWORD ready,
                         BOOL requestMatches, DWORD desktop, DWORD markerError)
{
    return !markerError && requestMatches && desktop == 0 && session && session != 0xffffffffu &&
           session == console && stop == WAIT_TIMEOUT && ready == WAIT_OBJECT_0;
}
