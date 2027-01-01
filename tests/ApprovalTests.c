// SPDX-License-Identifier: GPL-2.0-or-later
// Offline arithmetic only. No sign-in APIs, clocks or Windows settings.
typedef unsigned long long ULONGLONG;
typedef unsigned int DWORD;
typedef int BOOL;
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
    return 0;
}
