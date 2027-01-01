// SPDX-License-Identifier: GPL-2.0-or-later
// The provider must not restart the clock when it receives a service reply.
#define FINAL_CHECK_MS 1800u

static BOOL withinCheckWindow(ULONGLONG start, ULONGLONG now, DWORD timeout)
{
    return start != 0 && now >= start && now - start < timeout;
}
