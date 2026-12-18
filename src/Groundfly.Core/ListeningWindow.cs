namespace Groundfly.Core;

// Idle capture expires even if video, output audio or tool receipts are
// flowing continuously. Background VAD cannot extend a session indefinitely.
// The task planner receives its own bounded budget at an approved handoff.
internal sealed class ListeningWindow(long started)
{
    const long IdleMs=60_000, MaximumMs=300_000;
    readonly long origin=started;
    long last=started;
    bool ended;

    // A separately approved task has its own deadline. Returning from it
    // starts a new idle period without resetting the connection's origin.
    internal bool CanReturn(long now) => !ended && now>=last && now-origin<MaximumMs;
    internal TimeSpan AfterTask(long now) => Renew(now,true);
    internal TimeSpan OnSpeech(long now) => Renew(now,false);

    TimeSpan Renew(long now,bool fromTask)
    {
        if (!CanReturn(now) || !fromTask && now-last>=IdleMs)
        {
            ended=true;
            return TimeSpan.Zero;
        }
        last=now;
        return TimeSpan.FromMilliseconds(Math.Min(IdleMs,MaximumMs-(now-origin)));
    }
}
