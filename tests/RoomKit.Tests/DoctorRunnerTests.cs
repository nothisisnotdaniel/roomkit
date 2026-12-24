using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace RoomKit.Tests;

/// <summary><see cref="DoctorRunner"/>: concurrent doctor checks share one running check (one set of git calls,
/// counted by <see cref="FakeDoctorGit"/>), and nothing is kept once it ends. The root and one project each have an
/// empty <c>.git</c> folder, so one check makes exactly 3 git calls (1 + 2 x 1). That <c>.git</c> also makes the
/// app's claim watcher run real git in both folders at start, so every test runs its app through
/// <see cref="Hosted"/>, which stops it (ending that scan) before the root is deleted.</summary>
public sealed class DoctorRunnerTests : IDisposable
{
    private const int OneCheck = 3;

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly TempFactoryRoot root = new();

    private readonly FakeDoctorGit git = new();

    public DoctorRunnerTests()
    {
        Directory.CreateDirectory(Path.Combine(root.Path, ".git"));
        string alpha = root.AddProject("Alpha", "- [ ] [#1](backlog/001-a.md) Open one\n");
        Directory.CreateDirectory(Path.Combine(alpha, ".git"));
    }

    public void Dispose()
    {
        root.Dispose();
    }

    [Fact]
    public async Task ParallelRequests_ShareOneCheck_AndALaterRequestStartsAFreshOne()
    {
        await Hosted(async factory =>
        {
            HttpClient client = await factory.TokenClient();
            DoctorRunner runner = factory.Services.GetRequiredService<DoctorRunner>();

            Task<HttpResponseMessage> first = client.GetAsync("/api/doctor");
            await git.FirstCallSeen().WaitAsync(WaitLimit);
            Task<HttpResponseMessage> second = client.GetAsync("/api/doctor");
            WaitUntil(() => runner.Joined == 2, "2 joined callers");
            git.Open();
            using HttpResponseMessage a = await first.WaitAsync(WaitLimit);
            using HttpResponseMessage b = await second.WaitAsync(WaitLimit);

            Assert.Equal(HttpStatusCode.OK, a.StatusCode);
            Assert.Equal(HttpStatusCode.OK, b.StatusCode);
            Assert.Equal("no-store", a.Headers.CacheControl?.ToString());
            Assert.Equal("no-store", b.Headers.CacheControl?.ToString());
            string body = await a.Content.ReadAsStringAsync();
            Assert.Contains("\"stuck\"", body, StringComparison.Ordinal);
            Assert.Equal(body, await b.Content.ReadAsStringAsync());
            Assert.Equal(OneCheck, git.Count);

            using HttpResponseMessage later = await client.GetAsync("/api/doctor").WaitAsync(WaitLimit);

            Assert.Equal(HttpStatusCode.OK, later.StatusCode);
            Assert.Equal(2 * OneCheck, git.Count);
        });
    }

    [Fact]
    public async Task FailedCheck_ReachesEveryJoinedRequest_AndTheNextRequestTriesAgain()
    {
        await Hosted(async factory =>
        {
            HttpClient client = await factory.TokenClient();
            DoctorRunner runner = factory.Services.GetRequiredService<DoctorRunner>();
            git.Throw = new InvalidOperationException("doctor git broke");

            Task<HttpResponseMessage> first = client.GetAsync("/api/doctor");
            await git.FirstCallSeen().WaitAsync(WaitLimit);
            Task<HttpResponseMessage> second = client.GetAsync("/api/doctor");
            WaitUntil(() => runner.Joined == 2, "2 joined callers");
            git.Open();

            InvalidOperationException a = await Assert.ThrowsAsync<InvalidOperationException>(() => first.WaitAsync(WaitLimit));
            InvalidOperationException b = await Assert.ThrowsAsync<InvalidOperationException>(() => second.WaitAsync(WaitLimit));
            Assert.Equal("doctor git broke", a.Message);
            Assert.Equal("doctor git broke", b.Message);
            Assert.Equal(1, git.Count);

            git.Throw = null;
            using HttpResponseMessage next = await client.GetAsync("/api/doctor").WaitAsync(WaitLimit);

            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
            Assert.Equal(1 + OneCheck, git.Count);
        });
    }

    [Fact]
    public async Task FailedCheck_ThrowsTheSameExceptionToEveryJoinedCaller_AndIsNotKept()
    {
        await Hosted(async factory =>
        {
            await factory.Client();
            DoctorRunner runner = factory.Services.GetRequiredService<DoctorRunner>();
            InvalidOperationException broke = new("doctor git broke");
            git.Throw = broke;

            Task<DoctorReport> first = runner.Check();
            await git.FirstCallSeen().WaitAsync(WaitLimit);
            Task<DoctorReport> second = runner.Check();
            Assert.Equal(2, runner.Joined);
            git.Open();

            Assert.Same(broke, await Assert.ThrowsAsync<InvalidOperationException>(() => first.WaitAsync(WaitLimit)));
            Assert.Same(broke, await Assert.ThrowsAsync<InvalidOperationException>(() => second.WaitAsync(WaitLimit)));
            Assert.Equal(0, runner.Joined);

            git.Throw = null;
            DoctorReport report = await runner.Check().WaitAsync(WaitLimit);

            Assert.Empty(report.Unreadable);
            Assert.Equal(1 + OneCheck, git.Count);
        });
    }

    [Fact]
    public async Task CancelledFirstCaller_LeavesTheSharedCheckRunningForTheOther()
    {
        await Hosted(async factory =>
        {
            await factory.Client();
            DoctorRunner runner = factory.Services.GetRequiredService<DoctorRunner>();
            using CancellationTokenSource cancel = new();

            Task<DoctorReport> first = runner.Check().WaitAsync(cancel.Token);
            await git.FirstCallSeen().WaitAsync(WaitLimit);
            Task<DoctorReport> second = runner.Check();
            Assert.Equal(2, runner.Joined);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            git.Open();
            DoctorReport report = await second.WaitAsync(WaitLimit);

            Assert.Empty(report.Unreadable);
            Assert.Equal(OneCheck, git.Count);
        });
    }

    [Fact]
    public async Task AbortedFirstRequest_LeavesTheSharedCheckRunningForTheOther()
    {
        await Hosted(async factory =>
        {
            HttpClient client = await factory.TokenClient();
            DoctorRunner runner = factory.Services.GetRequiredService<DoctorRunner>();
            using CancellationTokenSource cancel = new();

            Task<HttpResponseMessage> first = client.GetAsync("/api/doctor", cancel.Token);
            await git.FirstCallSeen().WaitAsync(WaitLimit);
            Task<HttpResponseMessage> second = client.GetAsync("/api/doctor");
            WaitUntil(() => runner.Joined == 2, "2 joined callers");
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(WaitLimit));
            git.Open();
            using HttpResponseMessage b = await second.WaitAsync(WaitLimit);

            Assert.Equal(HttpStatusCode.OK, b.StatusCode);
            Assert.Equal(OneCheck, git.Count);
        });
    }

    [Fact]
    public async Task OneCheck_PassesTheThreeFixedGitArgumentLists()
    {
        git.Open();
        DoctorReport report = await DoctorCheck.Build(root.Path, FakeTime.Start, null, git).WaitAsync(WaitLimit);

        Assert.Empty(report.Unreadable);
        Assert.Equal(
            [
                "status --porcelain --untracked-files=all -- work/jobs",
                "rev-parse --verify --quiet refs/heads/develop",
                "branch --format=%(refname:short) --merged develop",
            ],
            git.Calls.Select(call => string.Join(" ", call)));
    }

    [Fact]
    public void ProcessDoctorGit_CallsProjectGitUnchanged_WithTheFixedLists()
    {
        string check = File.ReadAllText(Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit", "DoctorCheck.cs"));
        string seam = File.ReadAllText(Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit", "DoctorGit.cs"));

        Assert.Contains("return ProjectGit.Run(folder, arguments, timeout);", seam, StringComparison.Ordinal);
        Assert.Contains(
            "[\"status\", \"--porcelain\", \"--untracked-files=all\", \"--\", RoomContext.Jobs.JobsFolderPath], ProjectGit.Timeout",
            check, StringComparison.Ordinal);
        Assert.Contains(
            "[\"rev-parse\", \"--verify\", \"--quiet\", \"refs/heads/\" + ProjectGit.Branch], ProjectGit.Timeout",
            check, StringComparison.Ordinal);
        Assert.Contains(
            "[\"branch\", \"--format=%(refname:short)\", \"--merged\", target], ProjectGit.Timeout", check,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ProjectGit.Run(", check, StringComparison.Ordinal);
    }

    /// <summary>Runs <paramref name="test"/> against a sample app whose doctor git is the fake, then stops the app
    /// (also when the test fails) and disposes it, so nothing it started still uses the temp root.</summary>
    private async Task Hosted(Func<SampleServerFactory, Task> test)
    {
        await using SampleServerFactory factory = new(
            root.Path, addServices: services => services.Services.AddSingleton<IDoctorGit>(git));
        try
        {
            await test(factory);
        }
        finally
        {
            await factory.Stop();
        }
    }

    private static void WaitUntil(Func<bool> done, string what)
    {
        Assert.True(SpinWait.SpinUntil(done, WaitLimit), "Timed out waiting for " + what);
    }
}
