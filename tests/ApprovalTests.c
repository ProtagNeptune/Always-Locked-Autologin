// SPDX-License-Identifier: GPL-2.0-or-later
// Offline decisions only. No sign-in APIs, clocks or Windows settings.
typedef unsigned long long ULONGLONG;
typedef unsigned int DWORD;
typedef int BOOL;
#define WAIT_OBJECT_0 0u
#define WAIT_TIMEOUT 258u
#define WAIT_FAILED 0xffffffffu
#include "../src/native/Approval.h"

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
    if (!handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0) ||
        handoffReady(1, 2, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0) ||
        handoffReady(1, 0xffffffffu, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0) ||
        handoffReady(0, 0, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 0))
        return 5;
    // Withdrawal, service exit or any helper exit, including the lab observer.
    for (DWORD i = 0; i < 6; i++)
        if (handoffReady(1, 1, WAIT_OBJECT_0 + i, WAIT_OBJECT_0, 1, 0))
            return 6;
    if (handoffReady(1, 1, WAIT_FAILED, WAIT_OBJECT_0, 1, 0) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_FAILED, 1, 0) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_TIMEOUT, 1, 0))
        return 7;
    // Missing or changed request, Default, other or unreadable desktop.
    if (handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 0, 0) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 1) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 2) ||
        handoffReady(1, 1, WAIT_TIMEOUT, WAIT_OBJECT_0, 1, 9))
        return 8;
    return 0;
}
