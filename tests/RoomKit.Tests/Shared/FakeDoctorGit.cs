using System.Collections.Concurrent;

namespace RoomKit.Tests;

/// <summary>A fake doctor git: counts and records every call, holds each one until the test opens <see cref="Open"/>,
/// then throws <see cref="Throw"/> when it is set, else answers exit 0 with empty output. It never starts a
/// process.</summary>
internal sealed class FakeDoctorGit : IDoctorGit
{
    private readonly ConcurrentQueue<(string Folder, IReadOnlyList<string> Arguments)> calls = new();

    private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TaskCompletionSource firstCall = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The exception every call throws once the gate is open; <c>null</c> answers normally.</summary>
    public Exception? Throw { get; set; }

    /// <summary>How many calls there were.</summary>
    public int Count => calls.Count;

    /// <summary>Every call's argument list, in order.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Calls => calls.Select(call => call.Arguments).ToArray();

    /// <summary>Lets every held call, and every later one, go on.</summary>
    public void Open()
    {
        gate.TrySetResult();
    }

    /// <summary>Waits, bounded by <see cref="FakeUpdateHandler.WaitLimit"/>, until the first call came in.</summary>
    public Task FirstCallSeen()
    {
        return firstCall.Task.WaitAsync(FakeUpdateHandler.WaitLimit);
    }

    public async Task<GitResult> Run(string folder, IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        calls.Enqueue((folder, arguments.ToArray()));
        firstCall.TrySetResult();
        await gate.Task.WaitAsync(FakeUpdateHandler.WaitLimit);
        if (Throw is Exception exception)
        {
            throw exception;
        }

        return new GitResult(0, "");
    }
}
