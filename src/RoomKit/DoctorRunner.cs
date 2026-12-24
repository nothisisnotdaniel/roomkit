namespace RoomKit;

/// <summary>One <see cref="DoctorCheck"/> at a time for <c>/api/doctor</c>: a caller that comes while a check runs
/// awaits that same check, and the first caller after it ended starts a new one. No finished result or failure is
/// kept: the running check is cleared under the lock when it ends, before any caller sees its outcome. The shared
/// check takes no request's cancellation, so a caller that leaves does not stop it for the others.</summary>
internal sealed class DoctorRunner(
    FactoryRoot root, TimeProvider time, GithubBacklogWatcher github, IDoctorGit git)
{
    private readonly object gate = new();

    private Task<DoctorReport>? running;

    private int joined;

    /// <summary>How many callers joined the running check (the one that started it counts); 0 while none
    /// runs.</summary>
    internal int Joined
    {
        get
        {
            lock (gate)
            {
                return joined;
            }
        }
    }

    /// <summary>The running check's task, else a new check of the factory root at the current time with the GitHub
    /// backlogs' current snapshot.</summary>
    public Task<DoctorReport> Check()
    {
        TaskCompletionSource<DoctorReport> outcome;
        lock (gate)
        {
            if (running is not null)
            {
                joined++;
                return running;
            }

            outcome = new TaskCompletionSource<DoctorReport>(TaskCreationOptions.RunContinuationsAsynchronously);
            running = outcome.Task;
            joined = 1;
        }

        _ = Run(outcome);
        return outcome.Task;
    }

    private async Task Run(TaskCompletionSource<DoctorReport> outcome)
    {
        DoctorReport? report = null;
        Exception? failure = null;
        try
        {
            report = await DoctorCheck.Build(root.Path, time.GetUtcNow(), github.Snapshot(), git);
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        lock (gate)
        {
            running = null;
            joined = 0;
        }

        if (failure is not null)
        {
            outcome.SetException(failure);
        }
        else
        {
            outcome.SetResult(report!);
        }
    }
}
