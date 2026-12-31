// One instance per automatic sign-in. Only the watchdog loop advances it.
// The return value of an asynchronous request is never proof of a lock.
internal sealed class SessionRecovery
{
    internal enum Action { Wait, Confirm, Disconnect, SignOut }

    internal readonly int Session;
    long began;
    long requested = -1;
    bool disconnected;

    internal SessionRecovery(int session, long now)
    {
        Session = session;
        began = now;
    }

    internal Action Next(long now, int console, int connection, int flags, bool lockEvent)
    {
        if (flags == 0 && (lockEvent || connection == LabSession.Disconnected))
            return Action.Confirm;

        // Start a fresh interval on return, even after a long disconnection.
        if (connection == LabSession.Disconnected)
        {
            disconnected = true;
            requested = -1;
        }
        if (flags != 1 || console != Session || connection != LabSession.Active)
            return Action.Wait;
        if (disconnected)
        {
            disconnected = false;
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
