// SPDX-License-Identifier: GPL-2.0-or-later
// One instance per automatic sign-in. Only the watchdog loop advances it.
// The return value of an asynchronous request is never proof of a lock.
internal sealed class SessionRecovery
{
    internal enum Action { Wait, Confirm, Disconnect, SignOut }

    internal readonly int Session;
    long began;
    long requested = -1;
    bool away;

    internal SessionRecovery(int session, long now)
    {
        Session = session;
        began = now;
    }

    // Both the regular poll and the last check before a request can be the
    // only observation of a console move, disconnect or intervening lock.
    internal bool Observe(int console, int connection, int flags)
    {
        bool here = console == Session && connection == LabSession.Active;
        if (connection == LabSession.Disconnected || (console >= 0 && console != Session) ||
            (here && flags == 0))
        {
            away = true;
            requested = -1;
        }
        return here && flags == 1;
    }

    internal Action Next(long now, int console, int connection, int flags, bool lockEvent)
    {
        bool exposed = Observe(console, connection, flags);
        if (flags == 0 && (lockEvent || connection == LabSession.Disconnected))
            return Action.Confirm;

        if (!exposed) return Action.Wait;
        if (away)
        {
            away = false;
            began = now;
        }

        if (requested < 0)
            return now - began >= 10000 ? Action.Disconnect : Action.Wait;

        return now - requested >= 3000 ? Action.SignOut : Action.Wait;
    }

    internal void Requested(long now)
    {
        requested = now;
    }
}
