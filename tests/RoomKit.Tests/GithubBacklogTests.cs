using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace RoomKit.Tests;

/// <summary>A project whose <c>projects.json</c> row says <c>"backlog": "github"</c> reads its backlog through
/// <c>job.py backlog show</c> (<see cref="GithubBacklogWatcher"/>) and writes reorders and stop-line edits through
/// job.py (<see cref="GithubChange"/>). Every test has its own temp root, the sample app with <see cref="FakeJobPy"/>
/// and <see cref="FakeTime"/>; nothing runs python, gh or the network.</summary>
public sealed class GithubBacklogTests : IDisposable
{
    private const string Project = "Gamma";

    // No factory row: the factory's own GitHub backlog has its own tests (FactoryGithubBacklogTests).
    private const string GithubRows = "{\"Gamma\":{\"backlog\":\"github\"},\"Alpha\":{}}";

    // Rows: 0 #10, 1 #11, 2 stop, 3 #12 [?], 4 #13, 5 #14.
    private static readonly string Items =
        Item(10, " ", "Ten") + "," + Item(11, " ", "Eleven") + "," + Item(12, "?", "Twelve") + ","
        + Item(13, " ", "Thirteen") + "," + Item(14, " ", "Fourteen");

    private readonly TempFactoryRoot root = new();

    public GithubBacklogTests()
    {
        root.AddProject("Alpha", "- [ ] [#1](backlog/001-a.md) Alpha one\n- [h] Alpha task\n");
        string gamma = root.AddProject(Project, "- [ ] [#99](backlog/099-local.md) Local only\n- [h] Local task\n");
        TempFactoryRoot.AddStory(gamma, "099-local.md", "# Local only\n");
        root.WriteProjectsJson(GithubRows);
    }

    public void Dispose()
    {
        root.Dispose();
    }

    [Fact]
    public async Task Backlogs_ListTheShowJsonByRowWithItsVersionAndNoFile()
    {
        string items = Item(3, " ", "Third", "#1; Times#5", "bug") + "," + Item(1, "?", "First") + ","
            + Item(4, "x", "Fourth", job: "620-x") + "," + Item(5, "h", "Fifth", category: "nonsense") + ","
            + Item(2, " ", "Second");
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(items, "1"));
        HttpClient client = await Started(factory);

        JsonElement gamma = await Entry(client, Project);

        Assert.True(gamma.GetProperty("readable").GetBoolean());
        Assert.Equal(1, gamma.GetProperty("stopLine").GetInt32());
        Assert.Equal(Version(items, "1"), gamma.GetProperty("version").GetString());
        Assert.Equal(["0:3:Third", "5:2:Second"], Rows(gamma, "open"));
        Assert.Equal(["2:1:First"], Rows(gamma, "approval"));
        Assert.Equal(["4:5:Fifth"], Rows(gamma, "user"));
        Assert.Equal(["3:4:Fourth"], Rows(gamma, "done"));
        JsonElement third = gamma.GetProperty("open")[0];
        Assert.Equal("bug", third.GetProperty("category").GetString());
        Assert.Equal(2, third.GetProperty("after").GetArrayLength());
        Assert.Equal("→ 620-x", gamma.GetProperty("done")[0].GetProperty("rest").GetString());
        Assert.Equal(JsonValueKind.Null, gamma.GetProperty("user")[0].GetProperty("category").ValueKind);
        string all = gamma.GetRawText();
        Assert.DoesNotContain("Local", all, StringComparison.Ordinal);

        // Search, tasks, inbox and doctor read the same memory: no local line shows anywhere.
        foreach (string route in new[] { "/api/tasks", "/api/inbox", "/api/search?q=Local", "/api/doctor" })
        {
            string body = await client.GetStringAsync(route);
            Assert.DoesNotContain("Local", body, StringComparison.Ordinal);
        }

        Assert.Contains("Fifth", await client.GetStringAsync("/api/tasks"), StringComparison.Ordinal);
        Assert.Contains("First", await client.GetStringAsync("/api/inbox"), StringComparison.Ordinal);
        Assert.Contains("Third", await client.GetStringAsync("/api/search?q=Third"), StringComparison.Ordinal);
        Assert.Equal(["backlog show --project=Gamma --stories"], factory.JobPy.Lines);
    }

    [Fact]
    public async Task Version_DoesNotDependOnFetched()
    {
        await using SampleServerFactory factory = new(root.Path);
        string fetched = "2026-01-01T00:00:00Z";
        factory.JobPy.Respond = (_, _) => FakeJobPy.Exit(0, Json(Items, "2", fetched));
        HttpClient client = await Started(factory);
        string? first = (await Entry(client, Project)).GetProperty("version").GetString();

        fetched = "2026-02-02T00:00:00Z";
        await Tick(factory);

        Assert.Equal(first, (await Entry(client, Project)).GetProperty("version").GetString());
        Assert.Equal(2, factory.JobPy.Shows);
    }

    [Theory]
    [InlineData(2, "", "Traceback\nerror: gh \u0007failed\n", "error: gh failed")]
    [InlineData(5, "", "", "job.py backlog show exited with code 5")]
    [InlineData(0, "{\"items\":[{\"number\":\"x\"}]}", "", "job.py backlog show printed no valid backlog JSON")]
    [InlineData(0, "not json", "warn: slow\n", "warn: slow")]
    public async Task FailedRead_IsAFailureWithTheCleanedError(int exit, string stdout, string stderr, string error)
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (_, _) => FakeJobPy.Exit(exit, stdout, stderr);
        HttpClient client = await Started(factory);

        await AssertFailed(client, error);
    }

    [Fact]
    public async Task FailedRead_ErrorIsCappedAt300()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (_, _) => FakeJobPy.Exit(2, "", new string('e', 500) + "\n");
        HttpClient client = await Started(factory);

        await AssertFailed(client, new string('e', 300));
    }

    [Theory]
    [InlineData("error: bad credentials ghp_abcdefghij0123456789ABCDEFGHIJ012345", "error: bad credentials ***")]
    [InlineData("fatal: github_pat_11ABCDEFG0123456789_abcdefghij rejected", "fatal: *** rejected")]
    [InlineData("fatal: https://x-access-token:gho_secret0123@github.com/o/r.git failed",
        "fatal: https://***@github.com/o/r.git failed")]
    [InlineData("fatal: ghs_abcd\u0007efgh0123 denied", "fatal: *** denied")]
    public void LastLine_MasksSecrets(string stderr, string expected)
    {
        Assert.Equal(expected, JobPy.LastLine("Traceback\n" + stderr + "\n"));
    }

    [Fact]
    public void LastLine_MasksATokenTheCapWouldCut()
    {
        string stderr = new string('e', 290) + " ghp_abcdefghij0123456789ABCDEFGHIJ012345\n";

        Assert.Equal(new string('e', 290) + " " + JobPy.Masked, JobPy.LastLine(stderr));
    }

    [Fact]
    public void LastLine_KeepsTextWithoutSecrets()
    {
        const string Line = "error: gh api https://api.github.com/graphql: 502";

        Assert.Equal(Line, JobPy.LastLine(Line + "\n"));
    }

    [Fact]
    public async Task ShowPastItsTimeout_IsAFailure()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (_, token) => FakeJobPy.Hang(token);
        HttpClient client = await factory.TokenClient();
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 1, "the first show");

        Assert.Equal(GithubBacklog.LoadingReason, (await Entry(client, Project)).GetProperty("reason").GetString());
        Assert.True(factory.Time.Fire(JobPy.ShowTimeout) >= 1);
        await watcher.FirstRound.WaitAsync(FakeUpdateHandler.WaitLimit);

        await AssertFailed(client, "job.py backlog show did not finish in time");
    }

    [Fact]
    public async Task LoadingAndFailed_AreNeverAnEmptyReadableBacklog()
    {
        await using SampleServerFactory factory = new(root.Path);
        TaskCompletionSource<JobPyResult> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.JobPy.Respond = (_, _) => first.Task;
        HttpClient client = await factory.TokenClient();
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 1, "the first show");

        JsonElement loading = await Entry(client, Project);
        Assert.False(loading.GetProperty("readable").GetBoolean());
        Assert.Equal("loading", loading.GetProperty("reason").GetString());
        await AssertSkipped(client);

        first.SetResult(new JobPyResult(0, Json(Items, "2"), ""));
        await watcher.FirstRound.WaitAsync(FakeUpdateHandler.WaitLimit);
        Assert.True((await Entry(client, Project)).GetProperty("readable").GetBoolean());

        // A later failure replaces the success.
        factory.JobPy.Respond = (_, _) => FakeJobPy.Exit(2, "", "error: rate limited\n");
        await Tick(factory);
        await AssertFailed(client, "error: rate limited");
        await AssertSkipped(client);
    }

    [Fact]
    public async Task Show_RunsOncePer30sHoweverManyRequests()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Items, "2"));
        HttpClient client = await Started(factory);

        for (int index = 0; index < 20; index++)
        {
            await client.GetStringAsync(index % 2 == 0 ? "/api/backlogs" : "/api/tasks");
        }

        factory.Time.Now += TimeSpan.FromSeconds(29);
        await client.GetStringAsync("/api/inbox");
        Assert.Equal(1, factory.JobPy.Shows);

        factory.Time.Now += TimeSpan.FromSeconds(1);
        await Tick(factory);
        Assert.Equal(2, factory.JobPy.Shows);

        // A write 5 s after the timer read: exactly one extra show, at once.
        factory.Time.Now += TimeSpan.FromSeconds(5);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;
        using HttpResponseMessage written = await Change(client, version, "top", 1);
        Assert.Equal(HttpStatusCode.OK, written.StatusCode);
        Assert.Equal(3, factory.JobPy.Shows);
        Assert.Equal(["backlog move --project=Gamma 11 --top"], factory.JobPy.Writes);
    }

    [Fact]
    public async Task TwoWritesDuringARead_ShareOneQueuedReread()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Items, "2"));
        HttpClient client = await Started(factory);
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        TaskCompletionSource<JobPyResult> held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.IsShow(arguments) && factory.JobPy.Shows == 2
            ? held.Task
            : FakeJobPy.IsShow(arguments) ? FakeJobPy.Exit(0, Json(Items, "2")) : FakeJobPy.Exit(0);
        Assert.True(factory.Time.Fire(GithubBacklogWatcher.Interval) >= 1);
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 2, "the held show");

        Task<HttpResponseMessage> one = Change(client, version, "top", 1);
        Task<HttpResponseMessage> two = Change(client, version, "top", 4);
        FakeJobPy.WaitUntil(() => watcher.WaitingAsks(Project) == 2, "two queued re-reads");
        Assert.Equal(2, factory.JobPy.Shows);

        held.SetResult(new JobPyResult(0, Json(Items, "2"), ""));
        using HttpResponseMessage first = await one.WaitAsync(FakeUpdateHandler.WaitLimit);
        using HttpResponseMessage second = await two.WaitAsync(FakeUpdateHandler.WaitLimit);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(3, factory.JobPy.Shows);
        Assert.Equal(2, factory.JobPy.Writes.Count);
    }

    [Fact]
    public async Task Changes_FollowTheVersionTheFailureAndTheError()
    {
        await using SampleServerFactory factory = new(root.Path);
        string stdout = Json(Items, "2");
        factory.JobPy.Respond = (_, _) => FakeJobPy.Exit(0, stdout);
        await Started(factory);
        ClaimWatcher claims = factory.Services.GetRequiredService<ClaimWatcher>();

        string ready = Print(claims);
        await Tick(factory);
        Assert.Equal(ready, Print(claims));

        stdout = Json(Items, "3");
        await Tick(factory);
        string moved = Print(claims);
        Assert.NotEqual(ready, moved);

        factory.JobPy.Respond = (_, _) => FakeJobPy.Exit(2, "", "error: one\n");
        await Tick(factory);
        string failed = Print(claims);
        Assert.NotEqual(moved, failed);
        await Tick(factory);
        Assert.Equal(failed, Print(claims));

        factory.JobPy.Respond = (_, _) => FakeJobPy.Exit(2, "", "error: two\n");
        await Tick(factory);
        Assert.NotEqual(failed, Print(claims));

        // The file project's fingerprint never changes through the watcher.
        ChangesResponse changes = ChangeFingerprint.Build(root.Path, null, claims);
        Assert.Equal(ChangeFingerprint.Backlog(new ProjectFolder("Alpha", Path.Combine(root.Path, "Alpha"))),
            changes.Projects["Alpha"].Backlog);
    }

    [Theory]
    [InlineData("top", 1, null, null, "backlog move --project=Gamma 11 --top")]
    [InlineData("place", 4, 0, "before", "backlog move --project=Gamma 13 --before 10")]
    [InlineData("place", 0, 1, "after", "backlog move --project=Gamma 10 --before 12")]
    [InlineData("place", 0, 5, "after", "backlog move --project=Gamma 10 --bottom")]
    [InlineData("place", 0, 2, "after", "backlog move --project=Gamma 10 --before 12")]
    [InlineData("place", 5, 2, "after", "backlog move --project=Gamma 14 --before 12")]
    [InlineData("place", 4, 2, "before",
        "backlog move --project=Gamma 13 --before 12|backlog stop --project=Gamma --after 13")]
    [InlineData("stop_move", 2, 4, "before", "backlog stop --project=Gamma --before 13")]
    [InlineData("stop_move", 2, 0, "after", "backlog stop --project=Gamma --after 10")]
    [InlineData("stop_remove", 2, null, null, "unstop --project=Gamma")]
    public async Task Write_RunsTheJobPyCallsFromTheSnapshot(
        string action, int line, int? target, string? where, string expected)
    {
        await using SampleServerFactory factory = new(root.Path);
        int shows = 0;
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.IsShow(arguments)
            ? FakeJobPy.Exit(0, Json(Items, Interlocked.Increment(ref shows) == 1 ? "2" : "3"))
            : FakeJobPy.Exit(0);
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Change(client, version, action, line, target, where);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("committed").GetBoolean());
        Assert.True(json.RootElement.GetProperty("pushed").GetBoolean());
        Assert.Equal(Version(Items, "3"), json.RootElement.GetProperty("version").GetString());
        Assert.Equal(expected.Split('|'), factory.JobPy.Writes);
        Assert.Equal(2, factory.JobPy.Shows);
    }

    [Fact]
    public async Task StopAdd_RunsStopAfterTheItem()
    {
        string items = Item(10, " ", "Ten") + "," + Item(11, " ", "Eleven");
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (arguments, _) =>
            FakeJobPy.IsShow(arguments) ? FakeJobPy.Exit(0, Json(items, "null")) : FakeJobPy.Exit(0);
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Change(client, version, "stop_add", 0);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["backlog stop --project=Gamma --after 10"], factory.JobPy.Writes);
    }

    [Theory]
    [InlineData("top", 3, null, null)] // a [?] item
    [InlineData("top", 2, null, null)] // the stop line
    [InlineData("stop_add", 0, null, null)] // there is a stop line already
    [InlineData("stop_remove", 1, null, null)] // not the stop line
    [InlineData("stop_move", 2, 3, "before")] // a [?] target
    [InlineData("place", 3, 0, "before")] // [?] before [ ]
    [InlineData("place", 0, 9, "before")] // no such row
    public async Task Write_ThatDoesNotFitTheBacklog_IsInvalidAndRunsNothing(
        string action, int line, int? target, string? where)
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Items, "2"));
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Change(client, version, action, line, target, where);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(factory.JobPy.Writes);
        Assert.Equal(1, factory.JobPy.Shows);
    }

    [Fact]
    public async Task Write_WithAnOldVersion_IsChangedAndRunsNothing()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Items, "2"));
        HttpClient client = await Started(factory);

        using HttpResponseMessage response = await Change(client, Version(Items, "3"), "top", 1);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("changed", await ErrorOf(response));
        Assert.Empty(factory.JobPy.Writes);
    }

    [Theory]
    [InlineData(1, HttpStatusCode.Conflict, "refused")]
    [InlineData(6, HttpStatusCode.Conflict, "changed")]
    [InlineData(11, HttpStatusCode.Conflict, "changed")]
    [InlineData(2, HttpStatusCode.BadGateway, "github_failed")]
    [InlineData(-9, HttpStatusCode.BadGateway, "github_failed")]
    public async Task FailedWrite_MapsItsExitAndShowsTheMessage(int exit, HttpStatusCode status, string error)
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.IsShow(arguments)
            ? FakeJobPy.Exit(0, Json(Items, "2"))
            : FakeJobPy.Exit(exit, "", "detail\nerror: item \u001b[31m#11 moved\n\n");
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Change(client, version, "top", 1);

        Assert.Equal(status, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(error, json.RootElement.GetProperty("error").GetString());
        Assert.Equal("error: item [31m#11 moved", json.RootElement.GetProperty("message").GetString());
        Assert.Equal(1, factory.JobPy.Shows);
    }

    [Fact]
    public async Task WritePastItsTimeout_IsGithubFailed()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (arguments, token) =>
            FakeJobPy.IsShow(arguments) ? FakeJobPy.Exit(0, Json(Items, "2")) : FakeJobPy.Hang(token);
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        Task<HttpResponseMessage> pending = Change(client, version, "top", 1);
        FakeJobPy.WaitUntil(() => factory.JobPy.Writes.Count == 1, "the write");
        Assert.True(factory.Time.Fire(JobPy.WriteTimeout) >= 1);
        using HttpResponseMessage response = await pending.WaitAsync(FakeUpdateHandler.WaitLimit);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("github_failed", json.RootElement.GetProperty("error").GetString());
        Assert.Equal("job.py did not finish in time.", json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task PlaceBeforeTheStop_StopFails_StopSetsTheResponseAndTheRereadRuns()
    {
        await using SampleServerFactory factory = new(root.Path);
        int shows = 0;
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.IsShow(arguments)
            ? FakeJobPy.Exit(0, Json(Items, Interlocked.Increment(ref shows) == 1 ? "2" : "3"))
            : arguments[1] == "stop" ? FakeJobPy.Exit(2, "", "error: stop broke\n") : FakeJobPy.Exit(0);
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Change(client, version, "place", 4, 2, "before");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("error: stop broke", json.RootElement.GetProperty("message").GetString());
        Assert.Equal(
            ["backlog move --project=Gamma 13 --before 12", "backlog stop --project=Gamma --after 13"],
            factory.JobPy.Writes);
        Assert.Equal(2, factory.JobPy.Shows);
        Assert.Equal(Version(Items, "3"), (await Entry(client, Project)).GetProperty("version").GetString());
    }

    [Fact]
    public async Task PlaceBeforeTheStop_MoveFails_StopDoesNotRun()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.IsShow(arguments)
            ? FakeJobPy.Exit(0, Json(Items, "2"))
            : FakeJobPy.Exit(1, "", "error: refused\n");
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Change(client, version, "place", 4, 2, "before");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("refused", await ErrorOf(response));
        Assert.Equal(["backlog move --project=Gamma 13 --before 12"], factory.JobPy.Writes);
        Assert.Equal(1, factory.JobPy.Shows);
    }

    // Rows: 0 #10 [ ] bug with a story, 1 #11 [?] after #10, 2 #12 [h] with a story, 3 #13 [x] after #10 with a
    // story, 4 #14 [ ] after #10 and gamma#11, 5 #15 [?] after Other#10, 6 the stop line.
    private const string TenStory = "# Ten\n\nThe ten story.\n";

    private static readonly string EditItems =
        Item(10, " ", "Ten", category: "bug", story: "\"# Ten\\n\\nThe ten story.\\n\"") + ","
        + Item(11, "?", "Eleven", after: "#10") + ","
        + Item(12, "h", "Twelve", story: "\"# Twelve\\n\"") + ","
        + Item(13, "x", "Thirteen", after: "#10", story: "\"# Thirteen\\n\"") + ","
        + Item(14, " ", "Fourteen", after: "#10; gamma#11") + ","
        + Item(15, "?", "Fifteen", after: "Other#10");

    private static readonly string TenVersion = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(TenStory)));

    /// <summary>Each item edit with its request fields, the job.py argument list it runs (<c>|</c> between the
    /// arguments; <c>{sv}</c> is #10's story version, <c>{note}</c> the sample app's capture note) and its standard
    /// input.</summary>
    public static TheoryData<string, string, string, string?> EditActions => new()
    {
        { "approve", "\"line\":1", "backlog|approve|--project=Gamma|11", null },
        { "done", "\"line\":2", "backlog|done|--project=Gamma|12", null },
        { "drop", "\"line\":5", "backlog|drop|--project=Gamma|15", null },
        { "drop", "\"line\":4", "backlog|drop|--project=Gamma|14", null },
        { "drop", "\"line\":2", "backlog|drop|--project=Gamma|12", null }, // [h]
        { "title", "\"line\":0,\"title\":\" -x New title \"", "backlog|title|--project=Gamma|10|--|-x New title", null },
        { "title", "\"line\":2,\"title\":\"--help\"", "backlog|title|--project=Gamma|12|--|--help", null },
        {
            "story", "\"line\":0,\"storyVersion\":\"{sv}\",\"markdown\":\"# New\\n\\n--- text\\n\"",
            "backlog|story|--project=Gamma|--expect-story={sv}|10", "# New\n\n--- text\n"
        },
        {
            "note", "\"line\":0,\"storyVersion\":\"{sv}\",\"note\":\"--force  this\\nnote\"",
            "backlog|note|--project=Gamma|10|--|--force this note", null
        },
        { "category", "\"line\":0,\"storyVersion\":\"{sv}\",\"category\":\"ux\"", "category|--project=Gamma|10|ux", null },
        {
            "capture", "\"text\":\"-rf an idea\"",
            "backlog|capture|--project=Gamma|--title=-rf an idea|--text=-rf an idea|--note={note}", null
        },
        {
            "add", "\"where\":\"top\",\"title\":\"-New\",\"what\":\"w\",\"why\":\"y\",\"category\":\"ui\"",
            "add|--project=Gamma|--top|--|{\"title\":\"-New\",\"category\":\"ui\",\"what\":\"w\",\"why\":\"y\"}", null
        },
        {
            "add", "\"where\":\"bottom\",\"title\":\"New\",\"what\":\"w\\n\\\"q\\\"\",\"why\":\"y\",\"story\":\"s\","
                + "\"category\":\"docs\"",
            "add|--project=Gamma|--|{\"title\":\"New\",\"category\":\"docs\",\"what\":\"w\\n\\\"q\\\"\","
                + "\"why\":\"y\",\"story\":\"s\"}", null
        },
    };

    [Theory]
    [MemberData(nameof(EditActions))]
    public async Task Edit_RunsItsJobPyCallAndAnswersTheRereadsVersion(
        string action, string fields, string expected, string? input)
    {
        string[] before = BacklogFiles();
        await using SampleServerFactory factory = new(root.Path);
        int shows = 0;
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.IsShow(arguments)
            ? FakeJobPy.Exit(0, Json(EditItems, Interlocked.Increment(ref shows) == 1 ? "6" : "null"))
            : FakeJobPy.Exit(0);
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(client, version, action, fields);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string after = json.RootElement.GetProperty("version").GetString()!;
        Assert.NotEqual(version, after);
        Assert.Equal((await Entry(client, Project)).GetProperty("version").GetString(), after);
        string[] arguments = expected.Replace("{sv}", TenVersion, StringComparison.Ordinal)
            .Replace("{note}", SampleRoom.Options.CaptureNote, StringComparison.Ordinal).Split('|');
        Assert.Equal([string.Join('\0', arguments)], factory.JobPy.WriteCalls.Select(call => string.Join('\0', call)));
        Assert.Equal(new[] { input }, factory.JobPy.Inputs);
        Assert.Equal(2, factory.JobPy.Shows);
        Assert.Equal(before, BacklogFiles());
    }

    [Fact]
    public void AddJson_IsOneSerializedObject()
    {
        BacklogChangeRequest request = new(
            "Gamma", "v", "add", null, AddPosition.Top, "T \"x\"", "Wäö <b>", "Y", null, null, null, Category: "bug");

        string json = GithubChange.AddJson(request);

        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal(["title", "category", "what", "why"], document.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("T \"x\"", document.RootElement.GetProperty("title").GetString());
        Assert.Equal("Wäö <b>", document.RootElement.GetProperty("what").GetString());
        Assert.Equal("{\"title\":\"T \\\"x\\\"\",\"category\":\"bug\",\"what\":\"Wäö <b>\",\"why\":\"Y\"}", json);
    }

    /// <summary>Requests that do not fit the backlog: <c>400 invalid</c>, nothing run.</summary>
    public static TheoryData<string, string> InvalidEdits => new()
    {
        { "approve", "\"line\":0" }, // a [ ] row
        { "approve", "\"line\":6" }, // the stop line
        { "approve", "\"line\":9" }, // no row
        { "done", "\"line\":0" },
        { "done", "\"line\":3" }, // [x]
        { "drop", "\"line\":3" }, // [x]
        { "drop", "\"line\":6" },
        { "title", "\"line\":3,\"title\":\"New\"" },
        { "title", "\"line\":6,\"title\":\"New\"" },
        { "story", "\"line\":3,\"storyVersion\":\"{sv}\",\"markdown\":\"# New\\n\"" }, // [x]
        { "story", "\"line\":1,\"storyVersion\":\"{sv}\",\"markdown\":\"# New\\n\"" }, // no story text
        { "note", "\"line\":4,\"storyVersion\":\"{sv}\",\"note\":\"n\"" }, // no story text
        { "note", "\"line\":6,\"storyVersion\":\"{sv}\",\"note\":\"n\"" },
        { "category", "\"line\":0,\"storyVersion\":\"{sv}\",\"category\":\"bug\"" }, // the item's category
        { "category", "\"line\":3,\"storyVersion\":\"{sv}\",\"category\":\"ux\"" },
        { "add", "\"where\":\"top\",\"title\":\"New\",\"what\":\"w\",\"why\":\"y\",\"category\":\"security\"" },
        { "add", "\"where\":\"top\",\"title\":\"New\",\"what\":\"w\",\"why\":\"y\",\"category\":\"nope\"" },
    };

    [Theory]
    [MemberData(nameof(InvalidEdits))]
    public async Task Edit_ThatDoesNotFitTheBacklog_IsInvalidAndRunsNothing(string action, string fields)
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(EditItems, "6"));
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(client, version, action, fields);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid", await ErrorOf(response));
        Assert.Empty(factory.JobPy.Writes);
        Assert.Equal(1, factory.JobPy.Shows);
    }

    [Theory]
    [InlineData("story", "\"line\":0,\"storyVersion\":\"{old}\",\"markdown\":\"# New\\n\"")]
    [InlineData("note", "\"line\":0,\"storyVersion\":\"{old}\",\"note\":\"n\"")]
    [InlineData("category", "\"line\":0,\"storyVersion\":\"{old}\",\"category\":\"ux\"")]
    [InlineData("approve", "\"line\":1")]
    public async Task Edit_WithAnOldStoryOrBacklogVersion_IsChangedAndRunsNothing(string action, string fields)
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(EditItems, "6"));
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;
        string old = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("# Old\n")));

        using HttpResponseMessage response = await Edit(
            client, action == "approve" ? Version(EditItems, "null") : version, action,
            fields.Replace("{old}", old, StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("changed", await ErrorOf(response));
        Assert.Empty(factory.JobPy.Writes);
    }

    [Theory]
    [InlineData(0, new[] { 11, 14 })]
    [InlineData(1, new[] { 14 })]
    public async Task Drop_OfAnItemAnotherWaitsFor_IsWaitedOnAndRunsNothing(int line, int[] waiting)
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(EditItems, "6"));
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(client, version, "drop", "\"line\":" + line);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("waited_on", json.RootElement.GetProperty("error").GetString());
        Assert.Equal(waiting, json.RootElement.GetProperty("waiting").EnumerateArray().Select(number => number.GetInt32()));
        Assert.Empty(factory.JobPy.Writes);
    }

    [Fact]
    public async Task Drop_OfAUserItemAnotherWaitsFor_IsWaitedOnAndRunsNothing()
    {
        string items = Item(12, "h", "Twelve") + "," + Item(13, "x", "Thirteen", after: "#12") + ","
            + Item(14, " ", "Fourteen", after: "#12");
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(items, "null"));
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(client, version, "drop", "\"line\":0");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("waited_on", json.RootElement.GetProperty("error").GetString());
        Assert.Equal([14], json.RootElement.GetProperty("waiting").EnumerateArray().Select(number => number.GetInt32()));
        Assert.Empty(factory.JobPy.Writes);
    }

    [Fact]
    public async Task Add_WithoutACategory_IsRefusedWithAMessageAndRunsNothing()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(EditItems, "6"));
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(
            client, version, "add", "\"where\":\"top\",\"title\":\"New\",\"what\":\"w\",\"why\":\"y\"");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("refused", json.RootElement.GetProperty("error").GetString());
        string message = json.RootElement.GetProperty("message").GetString()!;
        Assert.Contains("category", message, StringComparison.Ordinal);
        Assert.DoesNotContain("job.py", message, StringComparison.Ordinal);
        Assert.Empty(factory.JobPy.Writes);
    }

    /// <summary>One request per item edit, for the exit theories.</summary>
    public static readonly (string Action, string Fields)[] OneOfEach =
    [
        ("approve", "\"line\":1"),
        ("done", "\"line\":2"),
        ("drop", "\"line\":5"),
        ("title", "\"line\":0,\"title\":\"New\""),
        ("story", "\"line\":0,\"storyVersion\":\"{sv}\",\"markdown\":\"# New\\n\""),
        ("note", "\"line\":0,\"storyVersion\":\"{sv}\",\"note\":\"n\""),
        ("category", "\"line\":0,\"storyVersion\":\"{sv}\",\"category\":\"ux\""),
        ("capture", "\"text\":\"an idea\""),
        ("add", "\"where\":\"top\",\"title\":\"New\",\"what\":\"w\",\"why\":\"y\",\"category\":\"ui\""),
    ];

    public static TheoryData<string, string, int, HttpStatusCode, string> FailedEdits()
    {
        TheoryData<string, string, int, HttpStatusCode, string> data = new();
        foreach ((string action, string fields) in OneOfEach)
        {
            data.Add(action, fields, 1, HttpStatusCode.Conflict, "refused");
            data.Add(action, fields, 6, HttpStatusCode.Conflict, "changed");
            data.Add(action, fields, 11, HttpStatusCode.Conflict, "changed");
            data.Add(action, fields, 2, HttpStatusCode.BadGateway, "github_failed");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FailedEdits))]
    public async Task FailedEdit_MapsItsExitShowsTheMessageAndLeavesTheFiles(
        string action, string fields, int exit, HttpStatusCode status, string error)
    {
        string[] before = BacklogFiles();
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.IsShow(arguments)
            ? FakeJobPy.Exit(0, Json(EditItems, "6"))
            : FakeJobPy.Exit(exit, "", "detail\nerror: item #10 is claimed\n\n");
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(client, version, action, fields);

        Assert.Equal(status, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(error, json.RootElement.GetProperty("error").GetString());
        Assert.Equal("error: item #10 is claimed", json.RootElement.GetProperty("message").GetString());
        Assert.Single(factory.JobPy.Writes);
        Assert.Equal(1, factory.JobPy.Shows);
        Assert.Equal(before, BacklogFiles());
    }

    public static TheoryData<string, string> EachEdit()
    {
        TheoryData<string, string> data = new();
        foreach ((string action, string fields) in OneOfEach)
        {
            data.Add(action, fields);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EachEdit))]
    public async Task EditPastItsTimeout_IsGithubFailed(string action, string fields)
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (arguments, token) =>
            FakeJobPy.IsShow(arguments) ? FakeJobPy.Exit(0, Json(EditItems, "6")) : FakeJobPy.Hang(token);
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        Task<HttpResponseMessage> pending = Edit(client, version, action, fields);
        FakeJobPy.WaitUntil(() => factory.JobPy.Writes.Count == 1, "the write");
        Assert.True(factory.Time.Fire(JobPy.WriteTimeout) >= 1);
        using HttpResponseMessage response = await pending.WaitAsync(FakeUpdateHandler.WaitLimit);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("github_failed", await ErrorOf(response));
    }

    [Fact]
    public async Task StoryWrite_ToARunnerWithoutInput_IsGithubFailed()
    {
        NoInputRunner own = new();
        await using SampleServerFactory factory = new(
            root.Path, addServices: services => services.Services.AddSingleton<IJobPyRunner>(own));
        own.Inner.Respond = Show(Json(EditItems, "6"));
        HttpClient client = await Started(factory);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(
            client, version, "story", "\"line\":0,\"storyVersion\":\"{sv}\",\"markdown\":\"# New\\n\"");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("github_failed", json.RootElement.GetProperty("error").GetString());
        Assert.Equal("this runner takes no input", json.RootElement.GetProperty("message").GetString());
        Assert.Empty(own.Inner.Writes);
    }

    /// <summary>A runner that implements only the call without input; it passes that call to a
    /// <see cref="FakeJobPy"/>.</summary>
    private sealed class NoInputRunner : IJobPyRunner
    {
        public FakeJobPy Inner { get; } = new();

        public Task<JobPyResult> Run(IReadOnlyList<string> arguments, CancellationToken cancellation)
        {
            return Inner.Run(arguments, cancellation);
        }
    }

    /// <summary>The project's <c>backlog.md</c> and story files with their bytes, as text.</summary>
    private string[] BacklogFiles()
    {
        string gamma = Path.Combine(root.Path, Project);
        return [.. Directory.EnumerateFiles(gamma, "*", SearchOption.AllDirectories)
            .Where(file => !file.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(file => Path.GetRelativePath(gamma, file) + ":" + Convert.ToHexString(File.ReadAllBytes(file)))];
    }

    private static Task<HttpResponseMessage> Edit(HttpClient client, string version, string action, string fields)
    {
        return client.PostAsync("/api/backlog/change", PushTestData.Json(
            "{\"project\":\"Gamma\",\"version\":\"" + version + "\",\"action\":\"" + action + "\","
            + fields.Replace("{sv}", TenVersion, StringComparison.Ordinal) + "}"));
    }

    // #10 has a story, #11 no story key, #12 a null story, #13 is there twice; #99 is only in the local files.
    private static readonly string StoryItems =
        Item(10, " ", "Ten\\u0007", category: "bug", story: "\"# Ten\\n\\nThe ten story.\\n\"") + ","
        + Item(11, " ", "Eleven") + "," + Item(12, "?", "Twelve", story: "null") + ","
        + Item(13, " ", "Thirteen", story: "\"# A\\n\"") + "," + Item(13, "h", "Thirteen again", story: "\"# B\\n\"");

    [Fact]
    public async Task Story_OfAGithubItem_IsServedFromMemory()
    {
        AddLocalStories();
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(StoryItems, "null"));
        HttpClient client = await Started(factory);

        using HttpResponseMessage response = await client.GetAsync("/api/story?project=Gamma&number=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Local", body, StringComparison.Ordinal);
        using JsonDocument json = JsonDocument.Parse(body);
        JsonElement story = json.RootElement;
        const string Markdown = "# Ten\n\nThe ten story.\n";
        Assert.Equal("Gamma", story.GetProperty("project").GetString());
        Assert.Equal(10, story.GetProperty("number").GetInt32());
        Assert.Equal("Ten", story.GetProperty("title").GetString());
        Assert.Equal(Markdown, story.GetProperty("markdown").GetString());
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Markdown))),
            story.GetProperty("storyVersion").GetString());
        Assert.Equal("bug", story.GetProperty("category").GetString());
        JsonElement blocks = story.GetProperty("blocks");
        Assert.Equal(StoryMarkdown.Parse(Markdown).Count, blocks.GetArrayLength());
        Assert.Contains("The ten story.", blocks.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("11", StoryEndpoint.GithubBody)]
    [InlineData("12", StoryEndpoint.GithubBody)]
    [InlineData("13", StoryEndpoint.NotFoundBody)]
    [InlineData("99", StoryEndpoint.NotFoundBody)]
    [InlineData("abc", StoryEndpoint.NotFoundBody)]
    [InlineData("10&number=10", StoryEndpoint.NotFoundBody)]
    public async Task Story_OfAGithubItemWithoutOneStory_Is404(string number, string expected)
    {
        AddLocalStories();
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(StoryItems, "null"));
        HttpClient client = await Started(factory);

        using HttpResponseMessage response = await client.GetAsync("/api/story?project=Gamma&number=" + number);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(expected, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Story_WhileLoadingAndAfterAFailure_Is503WithTheReason()
    {
        await using SampleServerFactory factory = new(root.Path);
        TaskCompletionSource<JobPyResult> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.JobPy.Respond = (_, _) => first.Task;
        HttpClient client = await factory.TokenClient();
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 1, "the first show");

        using HttpResponseMessage loading = await client.GetAsync("/api/story?project=Gamma&number=99");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, loading.StatusCode);
        Assert.Equal("{\"error\":\"unavailable\",\"reason\":\"loading\"}", await loading.Content.ReadAsStringAsync());

        first.SetResult(new JobPyResult(10, "", "Traceback\nerror: gh \u0007broke\n"));
        await watcher.FirstRound.WaitAsync(FakeUpdateHandler.WaitLimit);

        using HttpResponseMessage failed = await client.GetAsync("/api/story?project=Gamma&number=99");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(
            "{\"error\":\"unavailable\",\"reason\":\"github_failed\",\"message\":\"error: gh broke\"}",
            await failed.Content.ReadAsStringAsync());
        Assert.Equal(1, factory.JobPy.Shows);
    }

    [Fact]
    public async Task Story_NeverRunsJobPy_AndEveryReadAsksForStories()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(StoryItems, "null"));
        HttpClient client = await Started(factory);
        await Tick(factory);
        for (int index = 0; index < 10; index++)
        {
            using HttpResponseMessage story = await client.GetAsync("/api/story?project=Gamma&number=10");
            Assert.Equal(HttpStatusCode.OK, story.StatusCode);
        }

        Assert.Equal(2, factory.JobPy.Calls.Count);
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;
        using HttpResponseMessage written = await Change(client, version, "top", 1);

        Assert.Equal(HttpStatusCode.OK, written.StatusCode);
        Assert.Equal(
            ["backlog show --project=Gamma --stories", "backlog show --project=Gamma --stories",
                "backlog move --project=Gamma 11 --top", "backlog show --project=Gamma --stories"],
            factory.JobPy.Lines);
    }

    [Fact]
    public async Task Story_IsCleanedAndCapped()
    {
        string raw = "\\u0007a\\u200b\\tb\\r\\nc\\ud83d\\ude00" + new string('x', 70000);
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Item(10, " ", "Ten", story: "\"" + raw + "\""), "null"));
        HttpClient client = await Started(factory);

        using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync("/api/story?project=Gamma&number=10"));

        string prefix = "a\tb\nc\U0001F600";
        string markdown = json.RootElement.GetProperty("markdown").GetString()!;
        Assert.Equal(GithubBacklogWatcher.MaxStoryLength, markdown.Length);
        Assert.Equal(prefix + new string('x', GithubBacklogWatcher.MaxStoryLength - prefix.Length), markdown);
    }

    [Fact]
    public void CleanStory_NeverSplitsASurrogatePairAtTheCap()
    {
        string story = new string('x', GithubBacklogWatcher.MaxStoryLength - 1) + "\U0001F600";

        Assert.Equal(new string('x', GithubBacklogWatcher.MaxStoryLength - 1), GithubBacklogWatcher.CleanStory(story));
        Assert.Equal("a\U0001F600\tb\n", GithubBacklogWatcher.CleanStory("a\U0001F600\tb\n\ud800"));
    }

    [Theory]
    [InlineData("12")]
    [InlineData("true")]
    [InlineData("{\"text\":\"x\"}")]
    [InlineData("[\"x\"]")]
    public async Task Story_ThatIsNoStringOrNull_FailsTheRead(string story)
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Item(10, " ", "Ten", story: story), "null"));
        HttpClient client = await Started(factory);

        await AssertFailed(client, "job.py backlog show printed no valid backlog JSON");
    }

    [Fact]
    public void Version_IsTheSameWithAndWithoutStories()
    {
        string without = Item(10, " ", "Ten") + "," + Item(11, "?", "Eleven");
        string with = Item(10, " ", "Ten", story: "\"# Ten\\n\"") + "," + Item(11, "?", "Eleven", story: "null");

        (Backlog Backlog, string Version)? plain = GithubBacklogWatcher.Parse(Json(without, "1"));
        (Backlog Backlog, string Version)? stories = GithubBacklogWatcher.Parse(Json(with, "1"));

        Assert.NotNull(plain);
        Assert.NotNull(stories);
        Assert.Equal(Version(without, "1"), plain.Value.Version);
        Assert.Equal(plain.Value.Version, stories.Value.Version);
        Assert.All(stories.Value.Backlog.All, entry => Assert.Null(entry.Story));
    }

    [Fact]
    public async Task Changes_StoriesFollowTheStoryTextAlone()
    {
        await using SampleServerFactory factory = new(root.Path);
        string story = "\"# One\\n\"";
        factory.JobPy.Respond = (_, _) =>
            FakeJobPy.Exit(0, Json(Item(10, " ", "Ten", story: story) + "," + Item(11, " ", "Eleven"), "null"));
        HttpClient client = await Started(factory);
        ClaimWatcher claims = factory.Services.GetRequiredService<ClaimWatcher>();
        ProjectChanges first = ChangeFingerprint.Build(root.Path, null, claims).Projects[Project];
        string version = (await Entry(client, Project)).GetProperty("version").GetString()!;

        await Tick(factory);
        Assert.Equal(first, ChangeFingerprint.Build(root.Path, null, claims).Projects[Project]);

        story = "\"# Two\\n\"";
        factory.Time.Now += GithubBacklogWatcher.Interval;
        await Tick(factory);
        ProjectChanges changed = ChangeFingerprint.Build(root.Path, null, claims).Projects[Project];
        Assert.Equal(first.Backlog, changed.Backlog);
        Assert.NotEqual(first.Stories, changed.Stories);
        Assert.Equal(version, (await Entry(client, Project)).GetProperty("version").GetString());
        using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync("/api/story?project=Gamma&number=10"));
        Assert.Equal("# Two\n", json.RootElement.GetProperty("markdown").GetString());

        await Tick(factory);
        Assert.Equal(changed, ChangeFingerprint.Build(root.Path, null, claims).Projects[Project]);
    }

    [Fact]
    public async Task FileProjectStory_IsReadAsBefore()
    {
        string alpha = Path.Combine(root.Path, "Alpha");
        TempFactoryRoot.AddStory(alpha, "001-a.md", "# Alpha one\n\nFrom the file.\n");
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(StoryItems, "null"));
        HttpClient client = await Started(factory);

        using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync("/api/story?project=Alpha&number=1"));

        Assert.Equal("# Alpha one\n\nFrom the file.\n", json.RootElement.GetProperty("markdown").GetString());
        using HttpResponseMessage missing = await client.GetAsync("/api/story?project=Alpha&number=7");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(StoryEndpoint.NotFoundBody, await missing.Content.ReadAsStringAsync());
        Assert.DoesNotContain(factory.JobPy.Lines, line => line.Contains("Alpha", StringComparison.Ordinal));
    }

    // #20 a story word only in its story, #21 no story key, #22 a null story, #23 twice, #24 a story Category line
    // but no JSON category, #25 a JSON category that its story contradicts. "zebra" is in every story text.
    private static readonly string SearchItems =
        Item(20, " ", "Twenty", story: "\"# Twenty\\n\\nA zebra walks by.\\n\"") + ","
        + Item(21, " ", "Twenty-one") + "," + Item(22, "?", "Twenty-two", story: "null") + ","
        + Item(23, " ", "Twenty-three", story: "\"zebra A\\n\"") + ","
        + Item(23, "h", "Twenty-three again", story: "\"zebra B\\n\"") + ","
        + Item(24, " ", "Twenty-four", story: "\"# Four\\n\\nCategory: ui\\n\\nzebra\\n\"") + ","
        + Item(25, " ", "Twenty-five", category: "bug", story: "\"Category: ui\\n\\nzebra\\n\"");

    [Fact]
    public async Task Search_FindsAGithubItemByItsStoryTextAndLinksIt()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(SearchItems, "null"));
        HttpClient client = await Started(factory);

        JsonElement[] items = await Search(client, "/api/search?q=walks%20ZEBRA&project=Gamma");

        JsonElement twenty = Assert.Single(items);
        Assert.Equal(20, twenty.GetProperty("number").GetInt32());
        Assert.Equal("story", twenty.GetProperty("match").GetString());
        Assert.True(twenty.GetProperty("story").GetBoolean());
    }

    [Fact]
    public async Task Search_LinksOnlyAGithubItemWithOneStoryText()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(SearchItems, "null"));
        HttpClient client = await Started(factory);

        JsonElement[] items = await Search(client, "/api/search?q=Twenty&project=Gamma");

        Assert.Equal(
            ["20:True", "21:False", "22:False", "23:False", "23:False", "24:True", "25:True"],
            items.Select(item => item.GetProperty("number").GetInt32() + ":" + item.GetProperty("story").GetBoolean())
                .Order(StringComparer.Ordinal));
        // The story word finds every item with a story text, never one without (#21, #22).
        JsonElement[] zebra = await Search(client, "/api/search?q=zebra&project=Gamma");
        Assert.Equal(
            ["20", "23", "23", "24", "25"],
            zebra.Select(item => item.GetProperty("number").GetInt32().ToString(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
        Assert.All(zebra, item => Assert.Equal("story", item.GetProperty("match").GetString()));
    }

    [Fact]
    public async Task Search_CategoryOfAGithubItemIsTheJsonsElseItsStoryText()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(SearchItems, "null"));
        HttpClient client = await Started(factory);

        JsonElement ui = Assert.Single(await Search(client, "/api/search?category=ui&project=Gamma"));
        Assert.Equal(24, ui.GetProperty("number").GetInt32());
        Assert.Equal("ui", ui.GetProperty("category").GetString());
        Assert.Equal("filter", ui.GetProperty("match").GetString());
        JsonElement bug = Assert.Single(await Search(client, "/api/search?q=zebra&category=bug"));
        Assert.Equal(25, bug.GetProperty("number").GetInt32());
        Assert.Equal("bug", bug.GetProperty("category").GetString());
        JsonElement twenty = Assert.Single(await Search(client, "/api/search?q=%2320&project=Gamma"));
        Assert.Equal(JsonValueKind.Null, twenty.GetProperty("category").ValueKind);
    }

    [Fact]
    public async Task Search_OfAGithubProject_ReadsOnlyMemory()
    {
        string gamma = Path.Combine(root.Path, Project);
        File.WriteAllText(
            Path.Combine(gamma, "backlog.md"),
            "- [ ] [#20](backlog/020-local.md) Local twenty\n- [ ] [#21](backlog/021-local.md) Local twenty-one\n");
        TempFactoryRoot.AddStory(gamma, "020-local.md", "# Local twenty\n\nA quokka from the file.\n");
        TempFactoryRoot.AddStory(gamma, "021-local.md", "# Local twenty-one\n\nA zebra quokka from the file.\n");
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(SearchItems, "null"));
        HttpClient client = await Started(factory);

        Assert.Empty(await Search(client, "/api/search?q=quokka"));
        JsonElement[] zebra = await Search(client, "/api/search?q=zebra&project=Gamma");
        Assert.DoesNotContain(zebra, item => item.GetProperty("number").GetInt32() == 21);
        Assert.DoesNotContain(zebra, item => item.GetProperty("title").GetString()!.StartsWith("Local", StringComparison.Ordinal));
        Assert.Equal(["backlog show --project=Gamma --stories"], factory.JobPy.Lines);
    }

    [Fact]
    public async Task Search_OfAFileProject_LinksAndMatchesItsStoryFileAsBefore()
    {
        string alpha = Path.Combine(root.Path, "Alpha");
        TempFactoryRoot.AddStory(alpha, "001-a.md", "# Alpha one\n\nCategory: docs\n\nA zebra in a file.\n");
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(SearchItems, "null"));
        HttpClient client = await Started(factory);

        JsonElement one = Assert.Single(await Search(client, "/api/search?q=zebra&project=Alpha"));
        Assert.Equal("story", one.GetProperty("match").GetString());
        Assert.True(one.GetProperty("story").GetBoolean());
        Assert.Equal("docs", one.GetProperty("category").GetString());
        JsonElement task = Assert.Single(await Search(client, "/api/search?q=task&project=Alpha"));
        Assert.False(task.GetProperty("story").GetBoolean());
    }

    private static async Task<JsonElement[]> Search(HttpClient client, string route)
    {
        using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync(route));
        return [.. json.RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone())];
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{\"Alpha\":{\"backlog\":\"files\"},\"factory\":{\"backlog\":\"files\"}}")]
    public async Task FileProjects_NeverRunJobPy(string? projectsJson)
    {
        File.Delete(Path.Combine(root.Path, "factory", "projects.json"));
        if (projectsJson is not null)
        {
            root.WriteProjectsJson(projectsJson);
        }

        await using SampleServerFactory factory = new(root.Path);
        HttpClient client = await Started(factory);

        foreach (string route in new[] { "/api/backlogs", "/api/tasks", "/api/inbox", "/api/search?q=Local", "/api/doctor" })
        {
            await client.GetStringAsync(route);
        }

        await Tick(factory);
        JsonElement gamma = await Entry(client, Project);
        Assert.True(gamma.GetProperty("readable").GetBoolean());
        Assert.Equal("Local only", gamma.GetProperty("open")[0].GetProperty("title").GetString());
        Assert.Empty(factory.JobPy.Calls);
    }

    [Fact]
    public async Task FileProject_NextToAGithubProject_NeverRunsJobPy()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Items, "2"));
        HttpClient client = await Started(factory);
        JsonElement alpha = await Entry(client, "Alpha");
        string version = alpha.GetProperty("version").GetString()!;

        // Not a git repo: the file path refuses as before, and job.py is not asked.
        using HttpResponseMessage response = await client.PostAsync("/api/backlog/change", PushTestData.Json(
            "{\"project\":\"Alpha\",\"version\":\"" + version + "\",\"action\":\"top\",\"line\":0}"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("not_develop", await ErrorOf(response));
        Assert.True(alpha.GetProperty("readable").GetBoolean());
        Assert.DoesNotContain(factory.JobPy.Lines, line => line.Contains("Alpha", StringComparison.Ordinal)
            || line.Contains("factory", StringComparison.Ordinal));
    }

    [Fact]
    public void Rows_ReadOnlyGithubRowsAndTheFactoryOnlyWhenItSaysGithub()
    {
        Assert.Equal(["Gamma"], GithubBacklogRows.Read(root.Path).Order(StringComparer.Ordinal));
        root.WriteProjectsJson("[1,2]");
        Assert.Empty(GithubBacklogRows.Read(root.Path));
        root.WriteProjectsJson("﻿{\"Gamma\":{\"backlog\":\"GitHub\"},\"Beta\":{\"backlog\":\"github\"}}");
        Assert.Equal(["Beta"], GithubBacklogRows.Read(root.Path));

        // The factory row counts exactly like a project's.
        root.WriteProjectsJson("{\"factory\":{\"backlog\":\"github\"}}");
        Assert.Equal(["factory"], GithubBacklogRows.Read(root.Path));
        root.WriteProjectsJson("{\"Gamma\":{\"backlog\":\"github\"},\"factory\":{\"backlog\":\"github\"},\"Alpha\":{}}");
        Assert.Equal(["Gamma", "factory"], GithubBacklogRows.Read(root.Path).Order(StringComparer.Ordinal));
        foreach (string row in new[] { "{\"backlog\":\"files\"}", "{\"backlog\":\"GitHub\"}", "{}", "\"github\"", "[\"github\"]" })
        {
            root.WriteProjectsJson("{\"Gamma\":{\"backlog\":\"github\"},\"factory\":" + row + "}");
            Assert.Equal(["Gamma"], GithubBacklogRows.Read(root.Path));
        }
    }

    [Fact]
    public async Task Reader_IsLoadingBeforeTheFirstRead()
    {
        await using SampleServerFactory factory = new(root.Path);
        TaskCompletionSource<JobPyResult> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.JobPy.Respond = (_, _) => first.Task;
        await factory.TokenClient();
        GithubBacklogReader reader = factory.Services.GetRequiredService<GithubBacklogReader>();
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 1, "the first show");

        GithubBacklog state = reader.State(Project);

        Assert.Equal(GithubReadState.Loading, state.State);
        Assert.Equal("loading", state.Reason);
        Assert.Null(state.Backlog);
        Assert.Null(state.Version);
        Assert.False(state.IsReady);
        first.SetResult(new JobPyResult(0, Json(Items, "2"), ""));
        await factory.Services.GetRequiredService<GithubBacklogWatcher>().FirstRound.WaitAsync(FakeUpdateHandler.WaitLimit);
    }

    [Fact]
    public async Task Reader_GivesTheReadyBacklogWithTheEndpointsVersion()
    {
        string items = Item(3, " ", "Third\\u0007", "#1; Times#5", "bug") + "," + Item(1, "?", "First") + ","
            + Item(5, "h", "Fifth") + "," + Item(2, " ", "Second");
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(items, "1"));
        HttpClient client = await Started(factory);
        GithubBacklogReader reader = factory.Services.GetRequiredService<GithubBacklogReader>();

        GithubBacklog state = reader.State(Project);

        Assert.Equal(GithubReadState.Ready, state.State);
        Assert.True(state.IsReady);
        Assert.Null(state.Reason);
        Assert.Null(state.Error);
        Assert.Equal((await Entry(client, Project)).GetProperty("version").GetString(), state.Version);
        Assert.Equal(Version(items, "1"), state.Version);
        Backlog backlog = Assert.IsType<Backlog>(state.Backlog);
        Assert.Equal(1, backlog.StopLine);
        Assert.Equal(["0:3: :Third", "4:2: :Second"], backlog.Open.Select(Row));
        Assert.Equal(["2:1:?:First"], backlog.Approval.Select(Row));
        Assert.Equal(["3:5:h:Fifth"], backlog.User.Select(Row));
        Assert.Empty(backlog.Done);
        BacklogEntry third = backlog.Open[0];
        Assert.Equal("bug", third.Category);
        Assert.Equal([new BacklogDependency(null, 1), new BacklogDependency("Times", 5)], third.After);
        Assert.All(backlog.Open.Concat(backlog.Approval).Concat(backlog.User), entry => Assert.Null(entry.Story));
    }

    [Fact]
    public async Task Reader_GivesTheFailureWithTheEndpointsError()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = (_, _) => FakeJobPy.Exit(
            2, "", "Traceback\nerror: gh \u0007failed ghp_abcdefghij0123456789ABCDEFGHIJ012345\n");
        HttpClient client = await Started(factory);
        GithubBacklogReader reader = factory.Services.GetRequiredService<GithubBacklogReader>();

        GithubBacklog state = reader.State(Project);

        Assert.Equal(GithubReadState.Failed, state.State);
        Assert.Equal("github_failed", state.Reason);
        Assert.Null(state.Backlog);
        Assert.Equal("error: gh failed ***", state.Error);
        await AssertFailed(client, "error: gh failed ***");
    }

    [Fact]
    public async Task ReaderSnapshot_TellsGithubFromFileProjectsAndReadsTheReadyBacklog()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Items, "2"));
        await Started(factory);
        GithubBacklogReader reader = factory.Services.GetRequiredService<GithubBacklogReader>();

        GithubBacklogs snapshot = reader.Snapshot();

        Assert.True(snapshot.IsGithub(Project));
        Assert.False(snapshot.IsGithub("Alpha"));
        Assert.Equal(GithubReadState.Ready, snapshot.State(Project).State);
        BacklogFile file = Assert.IsType<BacklogFile>(
            snapshot.Read(new ProjectFolder(Project, Path.Combine(root.Path, Project))));
        Assert.Equal(Version(Items, "2"), file.Version);
        Assert.Empty(file.Bytes);
        Assert.Equal([10, 11, 13, 14], file.Backlog.Open.Select(entry => entry.Number ?? 0));
        BacklogFile alpha = Assert.IsType<BacklogFile>(
            snapshot.Read(new ProjectFolder("Alpha", Path.Combine(root.Path, "Alpha"))));
        Assert.Equal(1, alpha.Backlog.Open.Single().Number);
    }

    [Fact]
    public async Task Reader_RunsNoJobPy()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Items, "2"));
        await Started(factory);
        GithubBacklogReader reader = factory.Services.GetRequiredService<GithubBacklogReader>();
        Assert.Equal(1, factory.JobPy.Shows);

        for (int index = 0; index < 50; index++)
        {
            Assert.True(reader.Snapshot().IsGithub(Project));
            Assert.True(reader.State(Project).IsReady);
        }

        Assert.Equal(1, factory.JobPy.Shows);
        await Tick(factory);
        Assert.Equal(2, factory.JobPy.Shows);
        for (int index = 0; index < 50; index++)
        {
            _ = reader.Snapshot();
            _ = reader.State(Project);
        }

        Assert.Equal(2, factory.JobPy.Shows);
        Assert.Equal(["backlog show --project=Gamma --stories", "backlog show --project=Gamma --stories"], factory.JobPy.Lines);
    }

    [Fact]
    public async Task AppRegisteredRunner_GetsTheShowAndNoProcessStarts()
    {
        FakeJobPy own = new() { Respond = Show(Json(Items, "2")) };
        await using SampleServerFactory factory = new(
            root.Path, addServices: services => services.Services.AddSingleton<IJobPyRunner>(own));
        await Started(factory);
        FakeJobPy.WaitUntil(() => own.Shows == 1, "the app runner's show");

        Assert.Equal(["backlog show --project=Gamma --stories"], own.Lines);
        Assert.Empty(factory.JobPy.Calls);
        Assert.Same(own, factory.Services.GetRequiredService<IJobPyRunner>());
        Assert.True(factory.Services.GetRequiredService<GithubBacklogReader>().State(Project).IsReady);
    }

    // #1-#4 each level, #5 null, #6 no key, #7 unknown, #8 capitalised, #9 a bug item, #10 a number, #11 an object,
    // #12 a security item with an empty string.
    private static readonly string SeverityItems = string.Join(",",
        Item(1, " ", "One", category: "security", severity: "\"low\"", story: "\"# One\\n\""),
        Item(2, " ", "Two", category: "security", severity: "\"medium\""),
        Item(3, " ", "Three", category: "security", severity: "\"high\"", story: "\"# Three\\n\""),
        Item(4, " ", "Four", category: "security", severity: "\"critical\""),
        Item(5, " ", "Five", category: "security", severity: "null"),
        Item(6, " ", "Six", category: "security", severity: ""),
        Item(7, " ", "Seven", category: "security", severity: "\"severe\""),
        Item(8, " ", "Eight", category: "security", severity: "\"High\""),
        Item(9, " ", "Nine", category: "bug", severity: "\"high\"", story: "\"# Nine\\n\""),
        Item(10, " ", "Ten", category: "security", severity: "3"),
        Item(11, " ", "Eleven", category: "security", severity: "{\"level\":\"high\"}"),
        Item(12, " ", "Twelve", category: "security", severity: "\"\""));

    private static readonly string[] SeverityRows =
        ["1:low", "2:medium", "3:high", "4:critical", "5:", "6:", "7:", "8:", "9:", "10:", "11:", "12:"];

    [Fact]
    public async Task Severity_OfAGithubItem_IsItsValidatedJsonFieldInRowsAndReader()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(SeverityItems, "null"));
        HttpClient client = await Started(factory);
        GithubBacklogReader reader = factory.Services.GetRequiredService<GithubBacklogReader>();

        JsonElement gamma = await Entry(client, Project);
        GithubBacklog state = reader.State(Project);

        Assert.True(gamma.GetProperty("readable").GetBoolean());
        JsonElement[] open = [.. gamma.GetProperty("open").EnumerateArray()];
        Assert.Equal(SeverityRows, open.Select(row => row.GetProperty("number").GetInt32() + ":"
            + row.GetProperty("severity").GetString()));
        Assert.All(open.Skip(4), row => Assert.Equal(JsonValueKind.Null, row.GetProperty("severity").ValueKind));
        Assert.Equal(GithubReadState.Ready, state.State);
        Backlog backlog = Assert.IsType<Backlog>(state.Backlog);
        Assert.Equal(SeverityRows, backlog.Open.Select(entry => entry.Number + ":" + entry.Severity));
    }

    [Fact]
    public async Task Severity_OfAGithubItem_IsInItsStory()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(SeverityItems, "null"));
        HttpClient client = await Started(factory);

        foreach ((string number, string? expected) in new[] { ("3", "high"), ("1", "low"), ("9", (string?)null) })
        {
            using HttpResponseMessage response = await client.GetAsync("/api/story?project=Gamma&number=" + number);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            JsonElement severity = json.RootElement.GetProperty("severity");
            Assert.Equal(expected, severity.ValueKind == JsonValueKind.Null ? null : severity.GetString());
        }
    }

    /// <summary>Local files of the GitHub project with other text: none of it may show.</summary>
    private void AddLocalStories()
    {
        string gamma = Path.Combine(root.Path, Project);
        File.WriteAllText(
            Path.Combine(gamma, "backlog.md"),
            "- [ ] [#99](backlog/099-local.md) Local only\n- [ ] [#10](backlog/010-local.md) Local ten\n"
            + "- [ ] [#11](backlog/011-local.md) Local eleven\n");
        TempFactoryRoot.AddStory(gamma, "010-local.md", "# Local ten\n");
        TempFactoryRoot.AddStory(gamma, "011-local.md", "# Local eleven\n");
    }

    private static string Row(BacklogEntry entry)
    {
        return entry.Line + ":" + entry.Number + ":" + entry.Mark + ":" + entry.Title;
    }

    internal static string Item(
        int number, string mark, string title, string? after = null, string? category = null, string? job = null,
        string? story = null, string? severity = null)
    {
        StringBuilder text = new();
        text.Append("{\"number\":").Append(number).Append(",\"mark\":\"").Append(mark).Append("\",\"title\":\"")
            .Append(title).Append('"');
        text.Append(",\"after\":").Append(after is null ? "null" : "\"" + after + "\"");
        text.Append(",\"category\":").Append(category is null ? "null" : "\"" + category + "\"");
        // Raw JSON, like story: a quoted string, a number, an object; a missing key is "".
        if (severity != "")
        {
            text.Append(",\"severity\":").Append(severity ?? "null");
        }

        text.Append(",\"job\":").Append(job is null ? "null" : "\"" + job + "\"");
        text.Append(",\"issue\":").Append(100 + number);
        if (story is not null)
        {
            // Raw JSON: a quoted string, null or any other value.
            text.Append(",\"story\":").Append(story);
        }

        text.Append('}');
        return text.ToString();
    }

    internal static string Json(string items, string stop, string fetched = "2026-12-12T00:00:00Z")
    {
        return "{\"project\":\"Gamma\",\"fetched\":\"" + fetched + "\",\"items\":[" + items + "],\"stop\":" + stop + "}";
    }

    /// <summary>The expected version: SHA-256 of the compact <c>items</c> and <c>stop</c>.</summary>
    internal static string Version(string items, string stop)
    {
        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes("{\"items\":[" + items + "],\"stop\":" + stop + "}")));
    }

    [Fact]
    public async Task DashFolder_IsAFileBacklogAndItsNameNeverReachesJobPy()
    {
        root.AddProject("-x", "- [ ] [#7](backlog/007-dash.md) Dash one\n");
        root.WriteProjectsJson("{\"-x\":{\"backlog\":\"github\"},\"Gamma\":{\"backlog\":\"github\"}}");
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = Show(Json(Items, "2"));
        HttpClient client = await Started(factory);
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();

        Assert.Equal(["backlog show --project=Gamma --stories"], factory.JobPy.Lines);
        Assert.False(watcher.Snapshot().IsGithub("-x"));
        Assert.True(watcher.Snapshot().IsGithub(Project));
        JsonElement dash = await Entry(client, "-x");
        Assert.True(dash.GetProperty("readable").GetBoolean());
        Assert.Equal(["0:7:Dash one"], Rows(dash, "open"));

        // The round dropped the row, so the process-wide gate is already entered.
        Assert.False(GithubBacklogWatcher.DashGate.TryEnter());

        await Tick(factory);
        await Tick(factory);
        string[] routes = ["/api/backlogs", "/api/tasks", "/api/inbox", "/api/search?q=Dash", "/api/doctor"];
        foreach (string route in routes)
        {
            await client.GetStringAsync(route);
        }

        Assert.Equal(3, factory.JobPy.Shows);
        Assert.All(factory.JobPy.Lines, line => Assert.DoesNotContain("-x", line, StringComparison.Ordinal));
        IReadOnlyList<string> logs = factory.Logs.Lines;
        Assert.True(
            logs.Count(line => line.Contains(GithubBacklogWatcher.DashWarning, StringComparison.Ordinal)) <= 1);
        Assert.DoesNotContain(logs, line => line.Contains("-x", StringComparison.Ordinal));
        Assert.DoesNotContain("-x", GithubBacklogWatcher.DashWarning, StringComparison.Ordinal);
    }

    [Fact]
    public void OnceGate_LetsOnlyTheFirstCallThrough()
    {
        OnceGate gate = new();

        Assert.True(gate.TryEnter());
        Assert.False(gate.TryEnter());
        Assert.False(gate.TryEnter());
    }

    [Fact]
    public void DashWarning_IsLoggedOnceForAFreshGateAndNamesNoFolder()
    {
        using TempFactoryRoot own = new();
        own.AddProject("-x", "- [ ] Dash\n");
        own.AddProject("-y", "- [ ] Dash\n");
        own.AddProject(Project, "- [ ] Local\n");
        own.WriteProjectsJson(
            "{\"-x\":{\"backlog\":\"github\"},\"-y\":{\"backlog\":\"github\"},\"Gamma\":{\"backlog\":\"github\"}}");
        LogCapture logs = new();
        OnceGate gate = new();

        for (int round = 0; round < 3; round++)
        {
            Assert.Equal(
                [Project], GithubBacklogWatcher.GithubRows(own.Path, gate, logs.For<GithubBacklogWatcher>()));
        }

        Assert.Equal([GithubBacklogWatcher.DashWarning], logs.Lines.Select(line => line.Split(" | ")[0]));
        Assert.DoesNotContain(
            logs.Lines,
            line => line.Contains("-x", StringComparison.Ordinal) || line.Contains("-y", StringComparison.Ordinal));
    }

    internal static Func<IReadOnlyList<string>, CancellationToken, Task<JobPyResult>> Show(string stdout)
    {
        return (arguments, _) => FakeJobPy.IsShow(arguments) ? FakeJobPy.Exit(0, stdout) : FakeJobPy.Exit(0);
    }

    /// <summary>Starts the app and waits for the watcher's first round.</summary>
    internal static async Task<HttpClient> Started(SampleServerFactory factory)
    {
        HttpClient client = await factory.TokenClient();
        await factory.Services.GetRequiredService<GithubBacklogWatcher>().FirstRound.WaitAsync(FakeUpdateHandler.WaitLimit);
        return client;
    }

    /// <summary>Fires the 30 s timers and waits for the round the watcher's started.</summary>
    internal static async Task Tick(SampleServerFactory factory)
    {
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();
        // The timer callback stores the round it starts before Fire returns.
        Assert.True(factory.Time.Fire(GithubBacklogWatcher.Interval) >= 1);
        await watcher.LastRound.WaitAsync(FakeUpdateHandler.WaitLimit);
    }

    internal static async Task<JsonElement> Entry(HttpClient client, string name)
    {
        using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync("/api/backlogs"));
        return json.RootElement.GetProperty("projects").EnumerateArray()
            .Single(project => project.GetProperty("name").GetString() == name).Clone();
    }

    internal static List<string> Rows(JsonElement project, string group)
    {
        return project.GetProperty(group).EnumerateArray()
            .Select(entry => entry.GetProperty("line").GetInt32() + ":" + entry.GetProperty("number").GetInt32() + ":"
                + entry.GetProperty("title").GetString())
            .ToList();
    }

    private static async Task AssertFailed(HttpClient client, string error)
    {
        JsonElement gamma = await Entry(client, Project);
        Assert.False(gamma.GetProperty("readable").GetBoolean());
        Assert.Equal("github_failed", gamma.GetProperty("reason").GetString());
        Assert.Equal(error, gamma.GetProperty("error").GetString());
        foreach (string group in new[] { "open", "approval", "user", "done" })
        {
            Assert.Empty(gamma.GetProperty(group).EnumerateArray());
        }
    }

    /// <summary>Tasks and inbox list the project as unreadable, and none of its items.</summary>
    private static async Task AssertSkipped(HttpClient client)
    {
        foreach (string route in new[] { "/api/tasks", "/api/inbox" })
        {
            using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync(route));
            Assert.Contains(Project, json.RootElement.GetProperty("unreadable").EnumerateArray().Select(name => name.GetString()));
            Assert.DoesNotContain("Local", json.RootElement.GetRawText(), StringComparison.Ordinal);
        }
    }

    private string Print(ClaimWatcher claims)
    {
        return ChangeFingerprint.Build(root.Path, null, claims).Projects[Project].Backlog;
    }

    private static Task<HttpResponseMessage> Change(
        HttpClient client, string version, string action, int line, int? target = null, string? where = null)
    {
        string body = "{\"project\":\"Gamma\",\"version\":\"" + version + "\",\"action\":\"" + action + "\",\"line\":"
            + line + (target is int at ? ",\"target\":" + at : "") + (where is null ? "" : ",\"where\":\"" + where + "\"")
            + "}";
        return client.PostAsync("/api/backlog/change", PushTestData.Json(body));
    }

    internal static async Task<string?> ErrorOf(HttpResponseMessage response)
    {
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("error").GetString();
    }
}
