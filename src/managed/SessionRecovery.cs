// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Threading;

// Only the watchdog loop issues replies. Session callbacks can invalidate
// a reading while the loop is querying Windows. Never persist an approval.
internal sealed class ConsoleChecks
{
    // Bound the extra polling if the provider disappears after the first reply.
    const long ApprovalLifetimeMs = 15000;
    long revision, firstRevision, started;
    string expected;
    int firstSession;

    internal long Revision { get { return Interlocked.Read(ref revision); } }
    internal void Invalidate() { Interlocked.Increment(ref revision); }
    internal void Reset() { expected = null; }

    internal bool Pending(long now)
    {
        if (expected == null) return false;
        if (firstRevision == Revision && now >= started && now - started < ApprovalLifetimeMs)
            return true;
        Reset();
        return false;
    }

    static bool VacantAndLocked(int session, string user, int connection, int flags, int console)
    {
        return session > 0 && session == console && user == "empty" &&
               connection == LabSession.Connected && flags == 0;
    }

    internal void Observe(int session, string user, int connection, int flags, int console)
    {
        if (session != firstSession || !VacantAndLocked(session, user, connection, flags, console))
            Reset();
    }

    internal string Reply(long before, string request, int session, string user, int connection,
                          int flags, int console, long now)
    {
        // Consume the outstanding pair even on refusal. A new A replaces it.
        string second = Pending(now) ? expected : null;
        Reset();
        Guid attempt;
        if (request == null || request.Length != 39 ||
            !Guid.TryParseExact(request.Substring(1), "B", out attempt) || attempt == Guid.Empty ||
            !VacantAndLocked(session, user, connection, flags, console) || before != Revision)
            return "!" + request;

        if (request[0] == 'A')
        {
            expected = "B" + request.Substring(1);
            firstSession = session;
            firstRevision = before;
            started = now;
        }
        else if (request != second || session != firstSession || before != firstRevision)
            return "!" + request;

        return request + ":P:" + session.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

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
