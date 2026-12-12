using System.Collections.Concurrent;

namespace RoomKit.Tests;

/// <summary>A fake <c>job.py</c>: records every argument list and answers with <see cref="Respond"/>, by default
/// exit 1 like <c>backlog show</c> for a file backlog. It never starts a process.</summary>
internal sealed class FakeJobPy : IJobPyRunner
{
    private readonly ConcurrentQueue<IReadOnlyList<string>> calls = new();

    public Func<IReadOnlyList<string>, CancellationToken, Task<JobPyResult>> Respond { get; set; } =
        (_, _) => Task.FromResult(new JobPyResult(1, "", "error: not a GitHub backlog\n"));

    /// <summary>Every call so far, in order.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Calls => calls.ToArray();

    /// <summary>The calls as text, one space between the arguments.</summary>
    public IReadOnlyList<string> Lines => Calls.Select(call => string.Join(" ", call)).ToList();

    /// <summary>How many <c>backlog show</c> calls there were.</summary>
    public int Shows => Calls.Count(IsShow);

    /// <summary>The calls that are no <c>backlog show</c>.</summary>
    public IReadOnlyList<string> Writes => Calls.Where(call => !IsShow(call)).Select(call => string.Join(" ", call)).ToList();

    public static bool IsShow(IReadOnlyList<string> call)
    {
        return call.Count >= 2 && call[0] == "backlog" && call[1] == "show";
    }

    /// <summary>A finished run.</summary>
    public static Task<JobPyResult> Exit(int code, string stdout = "", string stderr = "")
    {
        return Task.FromResult(new JobPyResult(code, stdout, stderr));
    }

    /// <summary>A run that only ends when the runner cancels it (its timeout or the host stopping).</summary>
    public static async Task<JobPyResult> Hang(CancellationToken cancellation)
    {
        TaskCompletionSource never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using CancellationTokenRegistration registration = cancellation.Register(() => never.TrySetCanceled(cancellation));
        await never.Task;
        return new JobPyResult(0, "", "");
    }

    /// <summary>Waits, bounded by <see cref="FakeUpdateHandler.WaitLimit"/>, until <paramref name="done"/> holds; fails
    /// the test when it never does.</summary>
    public static void WaitUntil(Func<bool> done, string what)
    {
        Assert.True(SpinWait.SpinUntil(done, FakeUpdateHandler.WaitLimit), "Timed out waiting for " + what);
    }

    public Task<JobPyResult> Run(IReadOnlyList<string> arguments, CancellationToken cancellation)
    {
        calls.Enqueue([.. arguments]);
        return Respond(arguments, cancellation);
    }
}
