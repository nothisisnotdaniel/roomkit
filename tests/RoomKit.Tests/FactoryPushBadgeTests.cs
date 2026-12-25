using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace RoomKit.Tests;

/// <summary>The factory module's default push badge (#37): the blocked-job count, 999 when more and 0 when none
/// (AC-1), the same jobs and <see cref="IJobFormat.BlockedStages"/> as the job list (AC-3), a fresh read at every call
/// (AC-5) and a cancelled token that reads nothing (AC-6). Each test has its own temp root.</summary>
public sealed class FactoryPushBadgeTests : IDisposable
{
    private static readonly DateTimeOffset Start = FakeTime.Start;

    private readonly TempFactoryRoot root = new();

    public void Dispose()
    {
        root.Dispose();
    }

    [Fact]
    public async Task Current_CountsTheBlockedJobs()
    {
        SampleJobFormat.Write(root.Path, "1-a", "wait", Start);
        SampleJobFormat.Write(root.Path, "2-b", "wait", Start);
        SampleJobFormat.Write(root.Path, "3-c", "plan", Start);
        SampleJobFormat.Write(root.Path, "4-d", "make", Start);
        SampleJobFormat.Write(root.Path, "5-e", "done", Start);

        Assert.Equal(2, await new FactoryPushBadge(SampleRoom.Jobs, root.Path).Current(CancellationToken.None));
    }

    [Fact]
    public async Task Current_IsZeroWhenNoJobIsBlocked()
    {
        SampleJobFormat.Write(root.Path, "1-a", "plan", Start);
        SampleJobFormat.Write(root.Path, "2-b", "make", Start);
        SampleJobFormat.Write(root.Path, "3-c", "done", Start);

        Assert.Equal(0, await new FactoryPushBadge(SampleRoom.Jobs, root.Path).Current(CancellationToken.None));
    }

    [Fact]
    public async Task Current_IsZeroForAnEmptyJobsFolder()
    {
        Directory.CreateDirectory(Path.Combine(root.Path, "work", "jobs"));

        Assert.Equal(0, await new FactoryPushBadge(SampleRoom.Jobs, root.Path).Current(CancellationToken.None));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(5000)]
    public async Task Current_IsCappedAtTheMaximum(int blocked)
    {
        StubJobFormat format = new(Enumerable.Range(1, blocked).Select(n => Job(n + "-job", "wait")).ToArray());

        Assert.Equal(
            PushPayload.MaxBadge, await new FactoryPushBadge(format, root.Path).Current(CancellationToken.None));
    }

    [Fact]
    public async Task Current_UsesTheFormatsJobsAndBlockedStages()
    {
        SampleJobFormat.Write(root.Path, "1-a", "wait", Start);
        SampleJobFormat.Write(root.Path, "2-b", "make", Start);
        SampleJobFormat.Write(root.Path, "3-c", "plan", Start);
        SampleJobFormat.Write(root.Path, "4-d", "done", Start);
        SampleJobFormat.Write(root.Path, "Bad_Name", "wait", Start);
        Directory.CreateDirectory(Path.Combine(root.Path, "work", "jobs", "5-no-record"));
        WrappedFormat format = new(["wait", "make"]);

        int expected = format.ReadAll(root.Path).Count(job => job.Stage is "wait" or "make");
        int? count = await new FactoryPushBadge(format, root.Path).Current(CancellationToken.None);

        Assert.Equal(2, expected);
        Assert.Equal(expected, count);
        Assert.DoesNotContain(format.ReadAll(root.Path), job => job.Id is "Bad_Name" or "5-no-record");
    }

    [Fact]
    public async Task Current_ReadsTheJobsFreshAtEveryCall()
    {
        SampleJobFormat.Write(root.Path, "1-a", "wait", Start);
        SampleJobFormat.Write(root.Path, "2-b", "plan", Start);
        FactoryPushBadge badge = new(SampleRoom.Jobs, root.Path);

        int? first = await badge.Current(CancellationToken.None);
        SampleJobFormat.Write(root.Path, "2-b", "wait", Start);
        int? second = await badge.Current(CancellationToken.None);

        Assert.Equal(1, first);
        Assert.Equal(2, second);
    }

    [Fact]
    public async Task Current_WithACancelledTokenThrowsAndReadsNoJob()
    {
        StubJobFormat format = new([Job("1-a", "wait")]);
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new FactoryPushBadge(format, root.Path).Current(cancelled.Token));

        Assert.Equal(0, format.Reads);
    }

    internal static RoomJob Job(string id, string stage) =>
        new(id, "Alpha", "Job " + id, stage, "fast", null, null, null, null, null, null, null);

    /// <summary>A job format whose <see cref="ReadAll"/> returns fixed jobs and counts its calls; everything else
    /// is the sample format's.</summary>
    private sealed class StubJobFormat(IReadOnlyList<RoomJob> jobs) : WrappedFormatBase(SampleRoom.Jobs.BlockedStages)
    {
        private int reads;

        public int Reads => Volatile.Read(ref reads);

        public override IReadOnlyList<RoomJob> ReadAll(string factoryRoot)
        {
            Interlocked.Increment(ref reads);
            return jobs;
        }
    }

    /// <summary>The sample format with other blocked stages.</summary>
    private sealed class WrappedFormat(IReadOnlyList<string> blocked) : WrappedFormatBase(blocked);
}

/// <summary>The sample job format with other blocked stages, like the wrapper in <c>RoomKitGuardTests</c>.</summary>
internal class WrappedFormatBase(IReadOnlyList<string> blocked) : IJobFormat
{
    private readonly IJobFormat inner = SampleRoom.Jobs;

    public string JobsFolderPath => inner.JobsFolderPath;

    public IReadOnlyList<string> RecordFileNames => inner.RecordFileNames;

    public IReadOnlyList<string> Stages => inner.Stages;

    public IReadOnlyList<string> ActiveStages => inner.ActiveStages;

    public IReadOnlyList<string> BlockedStages => blocked;

    public string DoneStage => inner.DoneStage;

    public IReadOnlyList<string> ReviewKeys => inner.ReviewKeys;

    public Regex IdPattern => inner.IdPattern;

    public IReadOnlyList<RoomJobFolder> JobFolders(string factoryRoot) => inner.JobFolders(factoryRoot);

    public virtual IReadOnlyList<RoomJob> ReadAll(string factoryRoot) => inner.ReadAll(factoryRoot);
}

/// <summary>A sample factory app whose module format fails to read its jobs (AC-6). Building it makes that format the
/// process-wide <see cref="RoomContext"/> one, so it runs alone in the core room collection.</summary>
[Collection(CoreRoomCollection.Name)]
public sealed class FactoryPushBadgeAppTests : IDisposable
{
    private const string Secret = "secret /Users/someone/jobs";

    private readonly TempFactoryRoot root = new();

    public void Dispose()
    {
        root.Dispose();
    }

    [Fact]
    public async Task PushBadge_AFailingReadSendsThePushWithoutABadgeAndLogsOnlyTheFixedText()
    {
        root.AddProject("Alpha", "- [ ] [#1](backlog/001-a.md) Open one\n");
        FailingFormat format = new();
        await using SampleServerFactory factory = new(root.Path, jobs: format);
        HttpClient client = await factory.TokenClient();
        using PushReceiver receiver = new();
        (await PushTestData.Subscribe(client, receiver, PushTestData.AppleEndpoint)).Dispose();

        // Only the badge reads jobs from here on: the watcher's timer never fires.
        format.Fail = true;
        try
        {
            using HttpResponseMessage test = await client.PostAsync(PushEndpoint.TestRoute, null);

            Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        }
        finally
        {
            format.Fail = false;
        }

        PushRequest request = Assert.Single(factory.Push.Requests);
        Assert.Equal("{\"kind\":\"test\",\"reason\":\"Test notification\"}", receiver.DecryptText(request.Body));
        Assert.Equal(1, format.Failures);
        Assert.Equal(
            ["Push badge failed; sent without a badge"],
            factory.Logs.Entries
                .Where(entry => entry.Message.StartsWith("Push badge", StringComparison.Ordinal))
                .Select(entry => entry.Message));
        Assert.DoesNotContain(factory.Logs.Lines, line => line.Contains(Secret, StringComparison.Ordinal));
        Assert.Single(factory.Services.GetServices<IPushBadgeSource>());
    }

    /// <summary>The sample format, whose <see cref="ReadAll"/> throws while <see cref="Fail"/> is set.</summary>
    private sealed class FailingFormat() : WrappedFormatBase(SampleRoom.Jobs.BlockedStages)
    {
        private int failures;

        private volatile bool fail;

        public bool Fail
        {
            get => fail;
            set => fail = value;
        }

        public int Failures => Volatile.Read(ref failures);

        public override IReadOnlyList<RoomJob> ReadAll(string factoryRoot)
        {
            if (fail)
            {
                Interlocked.Increment(ref failures);
                throw new IOException(Secret);
            }

            return base.ReadAll(factoryRoot);
        }
    }
}
