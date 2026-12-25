using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace RoomKit.Tests;

/// <summary>The factory's own backlog when the <c>factory</c> row of <c>projects.json</c> says
/// <c>"backlog": "github"</c>: the <see cref="GithubBacklogWatcher"/> reads it with
/// <c>job.py backlog show --project=factory --stories</c>, and <c>/api/backlogs</c>, <c>/api/story</c> and
/// <c>/api/backlog/change</c> use that memory and job.py instead of the develop worktree. Without that row everything
/// stays on the develop worktree's files. Every test has its own temp root (and, where it needs one, a git repo with a
/// develop worktree inside it), the sample app with <see cref="FakeJobPy"/> and <see cref="FakeTime"/>; nothing runs
/// python, gh or the network.</summary>
public sealed class FactoryGithubBacklogTests : IDisposable
{
    private const string Factory = FactoryBacklog.Name;

    private const string FactoryRows =
        "{\"Gamma\":{\"backlog\":\"github\"},\"factory\":{\"backlog\":\"github\"},\"Alpha\":{}}";

    private const string FactoryShow = "backlog show --project=factory --stories";

    private const string GammaShow = "backlog show --project=Gamma --stories";

    private const string FiveStory = "# Five\n\nThe five story.\n";

    private const string RootBacklog = "- [ ] [#1](backlog/001-root.md) Root only\n";

    private const string DevelopBacklog =
        "- [ ] [#1](backlog/001-dev.md) Develop one\n- [ ] [#2](backlog/002-two.md) Develop two\n";

    private const string DevelopStory = "# Develop one\n\nThe develop story.\n";

    // Rows: 0 #5 [ ] bug with a story, 1 #6 [?], 2 #7 [h] with a null story, 3 the stop line, 4 #8 [ ] without a story.
    private static readonly string FactoryItems =
        GithubBacklogTests.Item(5, " ", "Factory five", category: "bug", story: "\"# Five\\n\\nThe five story.\\n\"")
        + "," + GithubBacklogTests.Item(6, "?", "Factory proposal")
        + "," + GithubBacklogTests.Item(7, "h", "Factory hand task", story: "null")
        + "," + GithubBacklogTests.Item(8, " ", "Factory eight");

    /// <summary><see cref="FactoryItems"/> without the stories: the version is over these.</summary>
    private static readonly string FactoryItemsWithoutStories =
        GithubBacklogTests.Item(5, " ", "Factory five", category: "bug")
        + "," + GithubBacklogTests.Item(6, "?", "Factory proposal")
        + "," + GithubBacklogTests.Item(7, "h", "Factory hand task")
        + "," + GithubBacklogTests.Item(8, " ", "Factory eight");

    private static readonly string GammaItems = GithubBacklogTests.Item(10, " ", "Gamma ten");

    private static readonly string FiveVersion =
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FiveStory)));

    private readonly TempFactoryRoot root = new();

    public FactoryGithubBacklogTests()
    {
        root.AddProject("Alpha", "- [ ] [#1](backlog/001-a.md) Alpha one (after: factory#5)\n- [h] Alpha task\n");
        root.AddProject("Gamma", "- [ ] [#99](backlog/099-local.md) Local only\n");
        root.WriteProjectsJson(FactoryRows);
    }

    public void Dispose()
    {
        root.Dispose();
    }

    [Fact]
    public async Task Rounds_ReadTheFactoryRowLikeAProject()
    {
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(FactoryItems, "3");
        await GithubBacklogTests.Started(factory);
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 2, "the first round");

        // Name order, one at a time: "Gamma" sorts before "factory".
        Assert.Equal([GammaShow, FactoryShow], factory.JobPy.Lines);

        await GithubBacklogTests.Tick(factory);
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 4, "the second round");
        Assert.Equal([GammaShow, FactoryShow, GammaShow, FactoryShow], factory.JobPy.Lines);

        await factory.Services.GetRequiredService<GithubBacklogWatcher>().Reread(Factory)
            .WaitAsync(FakeUpdateHandler.WaitLimit);
        Assert.Equal(5, factory.JobPy.Shows);
        Assert.Equal(FactoryShow, factory.JobPy.Lines[^1]);
    }

    [Fact]
    public async Task Backlogs_FactoryEntryComesFromTheShowJsonNotTheDevelopWorktree()
    {
        root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(FactoryItems, "3");
        HttpClient client = await GithubBacklogTests.Started(factory);

        using JsonDocument json = JsonDocument.Parse(await client.GetStringAsync("/api/backlogs"));
        JsonElement entry = json.RootElement.GetProperty("projects").EnumerateArray().Last();

        Assert.Equal(Factory, entry.GetProperty("name").GetString());
        Assert.True(entry.GetProperty("readable").GetBoolean());
        Assert.False(entry.GetProperty("pending").GetBoolean());
        Assert.False(entry.TryGetProperty("reason", out _));
        Assert.False(entry.TryGetProperty("error", out _));
        Assert.Equal(3, entry.GetProperty("stopLine").GetInt32());
        Assert.Equal(GithubBacklogTests.Version(FactoryItemsWithoutStories, "3"), entry.GetProperty("version").GetString());
        Assert.Equal(["0:5:Factory five", "4:8:Factory eight"], GithubBacklogTests.Rows(entry, "open"));
        Assert.Equal(["1:6:Factory proposal"], GithubBacklogTests.Rows(entry, "approval"));
        Assert.Equal(["2:7:Factory hand task"], GithubBacklogTests.Rows(entry, "user"));
        Assert.Equal("bug", entry.GetProperty("open")[0].GetProperty("category").GetString());
        string all = json.RootElement.GetRawText();
        Assert.DoesNotContain("Develop", all, StringComparison.Ordinal);
        Assert.DoesNotContain("Root only", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Backlogs_FactoryEntryIsLoadingThenFailedNeverAWorktreeReason()
    {
        await using SampleServerFactory factory = Server();
        TaskCompletionSource<JobPyResult> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.JobPy.Respond = (arguments, _) => IsFactoryShow(arguments)
            ? first.Task
            : FakeJobPy.Exit(0, GithubBacklogTests.Json(GammaItems, "null"));
        HttpClient client = await factory.TokenClient();
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 2, "the factory show");

        // There is no develop worktree: the file backlog would say no_worktree.
        JsonElement loading = await GithubBacklogTests.Entry(client, Factory);
        Assert.False(loading.GetProperty("readable").GetBoolean());
        Assert.Equal(GithubBacklog.LoadingReason, loading.GetProperty("reason").GetString());

        first.SetResult(new JobPyResult(2, "", "Traceback\nerror: gh \u0007failed\n"));
        await watcher.FirstRound.WaitAsync(FakeUpdateHandler.WaitLimit);

        JsonElement failed = await GithubBacklogTests.Entry(client, Factory);
        Assert.False(failed.GetProperty("readable").GetBoolean());
        Assert.Equal(GithubBacklog.FailedReason, failed.GetProperty("reason").GetString());
        Assert.Equal("error: gh failed", failed.GetProperty("error").GetString());
        Assert.Empty(failed.GetProperty("open").EnumerateArray());
    }

    [Theory]
    [InlineData(" ", true)]
    [InlineData("x", false)]
    public async Task Backlogs_AReadyFactoryBacklogCountsForAfter(string mark, bool waiting)
    {
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(GithubBacklogTests.Item(5, mark, "Factory five"), "null");
        HttpClient client = await GithubBacklogTests.Started(factory);

        JsonElement alpha = await GithubBacklogTests.Entry(client, "Alpha");

        Assert.Equal(waiting, alpha.GetProperty("open")[0].GetProperty("waiting").GetBoolean());
    }

    /// <summary>Each item edit of the factory backlog with its request fields, the job.py argument list it runs
    /// (<c>|</c> between the arguments, <c>{sv}</c> is #5's story version) and its standard input.</summary>
    public static TheoryData<string, string, string, string?> FactoryEdits => new()
    {
        { "approve", "\"line\":1", "backlog|approve|--project=factory|6", null },
        { "top", "\"line\":4", "backlog|move|--project=factory|8|--top", null },
        { "drop", "\"line\":4", "backlog|drop|--project=factory|8", null },
        { "title", "\"line\":0,\"title\":\"New title\"", "backlog|title|--project=factory|5|--|New title", null },
        {
            "story", "\"line\":0,\"storyVersion\":\"{sv}\",\"markdown\":\"# New\\n\"",
            "backlog|story|--project=factory|--expect-story={sv}|5", "# New\n"
        },
        {
            "note", "\"line\":0,\"storyVersion\":\"{sv}\",\"note\":\"a note\"",
            "backlog|note|--project=factory|5|--|a note", null
        },
        { "category", "\"line\":0,\"storyVersion\":\"{sv}\",\"category\":\"ux\"", "category|--project=factory|5|ux", null },
        {
            "add", "\"where\":\"top\",\"title\":\"New\",\"what\":\"w\",\"why\":\"y\",\"category\":\"ui\"",
            "add|--project=factory|--top|--|{\"title\":\"New\",\"category\":\"ui\",\"what\":\"w\",\"why\":\"y\"}", null
        },
    };

    [Theory]
    [MemberData(nameof(FactoryEdits))]
    public async Task Change_OfTheFactory_RunsJobPyAndLeavesEveryWorktree(
        string action, string fields, string expected, string? input)
    {
        string develop = root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        string before = GitState(develop);
        await using SampleServerFactory factory = Server();
        int shows = 0;
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.IsShow(arguments)
            ? FakeJobPy.Exit(0, IsFactoryShow(arguments)
                ? GithubBacklogTests.Json(FactoryItems, Interlocked.Increment(ref shows) == 1 ? "3" : "null")
                : GithubBacklogTests.Json(GammaItems, "null"))
            : FakeJobPy.Exit(0);
        HttpClient client = await GithubBacklogTests.Started(factory);
        string version = (await GithubBacklogTests.Entry(client, Factory)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(client, version, action, fields);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(GithubBacklogTests.Version(FactoryItemsWithoutStories, "null"), json.RootElement.GetProperty("version").GetString());
        string[] arguments = expected.Replace("{sv}", FiveVersion, StringComparison.Ordinal).Split('|');
        Assert.Equal([string.Join('\0', arguments)], factory.JobPy.WriteCalls.Select(call => string.Join('\0', call)));
        Assert.Equal(new[] { input }, factory.JobPy.Inputs);

        // The first round read Gamma and factory; the write re-read factory.
        Assert.Equal(3, factory.JobPy.Shows);
        Assert.Equal(FactoryShow, factory.JobPy.Lines[^1]);
        Assert.Equal(before, GitState(develop));
    }

    [Fact]
    public async Task Change_OfTheFactoryWithAStaleVersion_IsChangedAndRunsNothing()
    {
        string develop = root.AddFactoryDevelop(RootBacklog, DevelopBacklog);
        string before = GitState(develop);
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(FactoryItems, "3");
        HttpClient client = await GithubBacklogTests.Started(factory);

        using HttpResponseMessage response = await Edit(client, "stale", "top", "\"line\":4");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(BacklogChangeEndpoint.Changed, await GithubBacklogTests.ErrorOf(response));
        Assert.Empty(factory.JobPy.Writes);
        Assert.Equal(2, factory.JobPy.Shows);
        Assert.Equal(before, GitState(develop));
    }

    [Fact]
    public async Task Change_OfTheFactoryWhileAFactoryJobRuns_StillGoesToJobPy()
    {
        string develop = root.AddFactoryDevelop(RootBacklog, DevelopBacklog);
        string job = Path.Combine(root.Path, "work", "jobs", "1-factory-job");
        Directory.CreateDirectory(job);
        File.WriteAllText(Path.Combine(job, SampleJobFormat.FileName), "stage=make\nproject=factory\ntitle=Factory job\n");
        string before = GitState(develop);
        await using SampleServerFactory factory = Server();
        Assert.True(factory.Services.GetRequiredService<FactoryBacklog>().JobRunning());
        factory.JobPy.Respond = Shows(FactoryItems, "3");
        HttpClient client = await GithubBacklogTests.Started(factory);
        string version = (await GithubBacklogTests.Entry(client, Factory)).GetProperty("version").GetString()!;

        using HttpResponseMessage response = await Edit(client, version, "top", "\"line\":4");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["backlog move --project=factory 8 --top"], factory.JobPy.Writes);
        Assert.Equal(before, GitState(develop));
    }

    [Fact]
    public async Task Story_OfTheFactory_IsServedFromMemory()
    {
        root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(GithubBacklogTests.Item(1, " ", "Factory one", story: "\"# Factory one\\n\"")
            + "," + GithubBacklogTests.Item(2, " ", "Factory two"), "null");
        HttpClient client = await GithubBacklogTests.Started(factory);

        using HttpResponseMessage response = await client.GetAsync("/api/story?project=factory&number=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(Factory, json.RootElement.GetProperty("project").GetString());
        Assert.Equal("# Factory one\n", json.RootElement.GetProperty("markdown").GetString());

        // #2 has no story on GitHub; the develop worktree's story files are never read.
        using HttpResponseMessage none = await client.GetAsync("/api/story?project=factory&number=2");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal(StoryEndpoint.GithubBody, await none.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Story_OfTheFactory_IsUnavailableWhileLoadingOrFailed()
    {
        await using SampleServerFactory factory = Server();
        TaskCompletionSource<JobPyResult> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.JobPy.Respond = (arguments, _) => IsFactoryShow(arguments)
            ? first.Task
            : FakeJobPy.Exit(0, GithubBacklogTests.Json(GammaItems, "null"));
        HttpClient client = await factory.TokenClient();
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 2, "the factory show");

        using HttpResponseMessage loading = await client.GetAsync("/api/story?project=factory&number=5");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, loading.StatusCode);
        Assert.Equal(StoryEndpoint.LoadingBody, await loading.Content.ReadAsStringAsync());

        first.SetResult(new JobPyResult(2, "", "error: rate limited\n"));
        await factory.Services.GetRequiredService<GithubBacklogWatcher>().FirstRound.WaitAsync(FakeUpdateHandler.WaitLimit);

        using HttpResponseMessage failed = await client.GetAsync("/api/story?project=factory&number=5");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await failed.Content.ReadAsStringAsync());
        Assert.Equal(GithubBacklog.FailedReason, json.RootElement.GetProperty("reason").GetString());
        Assert.Equal("error: rate limited", json.RootElement.GetProperty("message").GetString());
    }

    /// <summary>The roots without a factory github row: no <c>projects.json</c>, invalid JSON, a factory row with
    /// another backlog, and no factory row next to a GitHub project.</summary>
    public static TheoryData<string?> NoFactoryRow => new()
    {
        null,
        "not json",
        "{\"Gamma\":{\"backlog\":\"github\"},\"factory\":{\"backlog\":\"files\"}}",
        "{\"Gamma\":{\"backlog\":\"github\"},\"Alpha\":{}}",
    };

    [Theory]
    [MemberData(nameof(NoFactoryRow))]
    public async Task NoFactoryRow_ReadsAndWritesTheDevelopWorktree(string? projectsJson)
    {
        string develop = root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        UseProjectsJson(projectsJson);
        string head = TempFactoryRoot.Git(develop, "rev-parse", "HEAD");
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(FactoryItems, "3");
        HttpClient client = await GithubBacklogTests.Started(factory);

        JsonElement entry = await GithubBacklogTests.Entry(client, Factory);
        Assert.True(entry.GetProperty("readable").GetBoolean());
        Assert.Equal(["0:1:Develop one", "1:2:Develop two"], GithubBacklogTests.Rows(entry, "open"));

        using HttpResponseMessage story = await client.GetAsync("/api/story?project=factory&number=1");
        Assert.Equal(HttpStatusCode.OK, story.StatusCode);
        using (JsonDocument json = JsonDocument.Parse(await story.Content.ReadAsStringAsync()))
        {
            Assert.Equal(DevelopStory, json.RootElement.GetProperty("markdown").GetString());
        }

        using HttpResponseMessage response = await Edit(
            client, entry.GetProperty("version").GetString()!, "top", "\"line\":1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual(head, TempFactoryRoot.Git(develop, "rev-parse", "HEAD"));
        Assert.StartsWith(
            "- [ ] [#2]", File.ReadAllText(Path.Combine(develop, "factory", "backlog.md")), StringComparison.Ordinal);
        Assert.DoesNotContain(factory.JobPy.Lines, line => line.Contains(Factory, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(NoFactoryRow))]
    public async Task NoFactoryRow_WithoutTheWorktree_IsNoWorktree(string? projectsJson)
    {
        UseProjectsJson(projectsJson);
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(FactoryItems, "3");
        HttpClient client = await GithubBacklogTests.Started(factory);

        JsonElement entry = await GithubBacklogTests.Entry(client, Factory);
        Assert.False(entry.GetProperty("readable").GetBoolean());
        Assert.Equal(FactoryBacklog.NoWorktree, entry.GetProperty("reason").GetString());

        using HttpResponseMessage story = await client.GetAsync("/api/story?project=factory&number=5");
        Assert.Equal(HttpStatusCode.NotFound, story.StatusCode);
        Assert.Equal(StoryEndpoint.NotFoundBody, await story.Content.ReadAsStringAsync());

        using HttpResponseMessage response = await Edit(client, "v", "top", "\"line\":0");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(FactoryBacklog.NoWorktree, await GithubBacklogTests.ErrorOf(response));
        Assert.DoesNotContain(factory.JobPy.Lines, line => line.Contains(Factory, StringComparison.Ordinal));
    }

    [Fact]
    public async Task OtherRoutesAndPushes_GainNoFactoryEntry()
    {
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(FactoryItems, "3");
        HttpClient client = await GithubBacklogTests.Started(factory);
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();
        Assert.True(watcher.State(Factory).IsReady);

        foreach (string route in new[] { "/api/tasks", "/api/inbox" })
        {
            string body = await client.GetStringAsync(route);
            Assert.DoesNotContain("Factory ", body, StringComparison.Ordinal);
            Assert.DoesNotContain("\"factory\"", body, StringComparison.Ordinal);
        }

        // Doctor names "factory" only for the root's own git state (this root is no repo), as without the row.
        string doctor = await client.GetStringAsync("/api/doctor");
        Assert.DoesNotContain("Factory ", doctor, StringComparison.Ordinal);
        root.WriteProjectsJson("{\"Gamma\":{\"backlog\":\"github\"},\"Alpha\":{}}");
        Assert.Equal(await client.GetStringAsync("/api/doctor"), doctor);
        root.WriteProjectsJson(FactoryRows);

        // /api/search does list the factory (Search_FactoryItemsComeFromMemoryOnly).
        // The fingerprints behind /api/changes (the app maps the route).
        ClaimWatcher claims = factory.Services.GetRequiredService<ClaimWatcher>();
        Assert.Equal(
            ["Alpha", "Gamma"],
            ChangeFingerprint.Build(root.Path, null, claims).Projects.Keys.Order(StringComparer.Ordinal));

        // A new [?] item on the factory backlog is no push event; one on Gamma is.
        FactoryPushSource push = new(new FactoryRoot(root.Path), watcher);
        Assert.Empty(await push.Collect(CancellationToken.None));
        factory.JobPy.Respond = (arguments, _) => FakeJobPy.Exit(0, IsFactoryShow(arguments)
            ? GithubBacklogTests.Json(FactoryItems + "," + GithubBacklogTests.Item(9, "?", "Factory nine"), "3")
            : GithubBacklogTests.Json(GammaItems + "," + GithubBacklogTests.Item(11, "?", "Gamma eleven"), "null"));
        await GithubBacklogTests.Tick(factory);
        IReadOnlyList<PushEvent> events = await push.Collect(CancellationToken.None);
        Assert.Equal(["Gamma"], events.Select(item => item.Payload.Project));
    }

    [Fact]
    public async Task Search_FactoryItemsComeFromMemoryOnly()
    {
        root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        await using SampleServerFactory factory = Server();
        factory.JobPy.Respond = Shows(FactoryItems, "3");
        HttpClient client = await GithubBacklogTests.Started(factory);
        int calls = factory.JobPy.Calls.Count;

        using (JsonDocument json = await SearchFactoryTests.Search(client, "?q=Factory%20five"))
        {
            JsonElement item = Assert.Single(SearchFactoryTests.Items(json));
            Assert.Equal("factory#5", SearchFactoryTests.Key(item));
            Assert.Equal("title", item.GetProperty("match").GetString());
            Assert.True(item.GetProperty("story").GetBoolean());
            Assert.Equal("bug", item.GetProperty("category").GetString());
            Assert.Equal(["Alpha", "Gamma", Factory], SearchFactoryTests.Strings(json.RootElement.GetProperty("projects")));
            Assert.Empty(json.RootElement.GetProperty("unreadable").EnumerateArray());
        }

        using (JsonDocument json = await SearchFactoryTests.Search(client, "?q=five%20story"))
        {
            JsonElement item = Assert.Single(SearchFactoryTests.Items(json));
            Assert.Equal("factory#5", SearchFactoryTests.Key(item));
            Assert.Equal("story", item.GetProperty("match").GetString());
        }

        using (JsonDocument json = await SearchFactoryTests.Search(client, "?q=factory%238"))
        {
            JsonElement item = Assert.Single(SearchFactoryTests.Items(json));
            Assert.Equal("number", item.GetProperty("match").GetString());
            Assert.False(item.GetProperty("story").GetBoolean());
        }

        using (JsonDocument json = await SearchFactoryTests.Search(client, "?mark=open&project=factory"))
        {
            Assert.Equal(["factory#5", "factory#8"], SearchFactoryTests.Items(json).Select(SearchFactoryTests.Key));
        }

        using (JsonDocument json = await SearchFactoryTests.Search(client, "?q=Factory&project=Gamma"))
        {
            Assert.Empty(SearchFactoryTests.Items(json));
        }

        // The develop worktree and the root checkout are never read.
        foreach (string word in new[] { "Develop", "Root", "develop%20story" })
        {
            using JsonDocument json = await SearchFactoryTests.Search(client, "?q=" + word);
            Assert.Empty(SearchFactoryTests.Items(json));
        }

        Assert.Equal(calls, factory.JobPy.Calls.Count);
    }

    [Fact]
    public async Task Search_FactoryIsUnreadableWhileLoadingAndAfterAFailedRead()
    {
        root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        await using SampleServerFactory factory = Server();
        TaskCompletionSource<JobPyResult> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.JobPy.Respond = (arguments, _) => IsFactoryShow(arguments)
            ? first.Task
            : FakeJobPy.Exit(0, GithubBacklogTests.Json(GammaItems, "null"));
        HttpClient client = await factory.TokenClient();
        GithubBacklogWatcher watcher = factory.Services.GetRequiredService<GithubBacklogWatcher>();
        FakeJobPy.WaitUntil(() => factory.JobPy.Shows == 2, "the factory show");
        Assert.False(watcher.State(Factory).IsReady);

        await AssertFactoryUnreadable(client);

        first.SetResult(new JobPyResult(2, "", "error: gh failed\n"));
        await watcher.FirstRound.WaitAsync(FakeUpdateHandler.WaitLimit);
        Assert.Equal(GithubBacklog.FailedReason, watcher.State(Factory).Reason);

        await AssertFactoryUnreadable(client);
    }

    /// <summary>The factory is listed and unreadable, and Alpha's and Gamma's results are as without it; nothing
    /// is read from the develop worktree.</summary>
    private static async Task AssertFactoryUnreadable(HttpClient client)
    {
        using (JsonDocument json = await SearchFactoryTests.Search(client, "?q=one"))
        {
            Assert.Equal(["Alpha#1"], SearchFactoryTests.Items(json).Select(SearchFactoryTests.Key));
            Assert.Equal(["Alpha", "Gamma", Factory], SearchFactoryTests.Strings(json.RootElement.GetProperty("projects")));
            Assert.Equal([Factory], SearchFactoryTests.Strings(json.RootElement.GetProperty("unreadable")));
        }

        using (JsonDocument json = await SearchFactoryTests.Search(client, "?q=ten&project=Gamma"))
        {
            Assert.Equal(["Gamma#10"], SearchFactoryTests.Items(json).Select(SearchFactoryTests.Key));
            Assert.Equal([Factory], SearchFactoryTests.Strings(json.RootElement.GetProperty("unreadable")));
        }
    }

    /// <summary>The sample app with the factory's develop worktree at <see cref="TempFactoryRoot.FactoryDevelopPath"/>,
    /// inside the test's own temp folder (missing unless the test made it).</summary>
    private SampleServerFactory Server()
    {
        return new SampleServerFactory(
            root.Path,
            addServices: services => services.Services.AddSingleton(new FactoryBacklog(root.Path, root.FactoryDevelopPath)));
    }

    private void UseProjectsJson(string? projectsJson)
    {
        File.Delete(Path.Combine(root.Path, "factory", "projects.json"));
        if (projectsJson is not null)
        {
            root.WriteProjectsJson(projectsJson);
        }
    }

    private static bool IsFactoryShow(IReadOnlyList<string> arguments)
    {
        return FakeJobPy.IsShow(arguments) && arguments.Contains("--project=" + Factory);
    }

    /// <summary>Answers the factory's show with <paramref name="items"/>, Gamma's with one item, every write with
    /// exit 0.</summary>
    private static Func<IReadOnlyList<string>, CancellationToken, Task<JobPyResult>> Shows(string items, string stop)
    {
        return (arguments, _) => !FakeJobPy.IsShow(arguments)
            ? FakeJobPy.Exit(0)
            : FakeJobPy.Exit(0, IsFactoryShow(arguments)
                ? GithubBacklogTests.Json(items, stop)
                : GithubBacklogTests.Json(GammaItems, "null"));
    }

    /// <summary>The develop worktree's and the root checkout's HEAD and status, and the root repo's branches.</summary>
    private string GitState(string develop)
    {
        return string.Join(
            "\n",
            TempFactoryRoot.Git(develop, "rev-parse", "HEAD"),
            TempFactoryRoot.Git(develop, "status", "--porcelain"),
            TempFactoryRoot.Git(root.Path, "rev-parse", "HEAD"),
            TempFactoryRoot.Git(root.Path, "status", "--porcelain"),
            TempFactoryRoot.Git(root.Path, "branch", "--list", "--format=%(refname)"),
            TempFactoryRoot.Git(root.Path, "worktree", "list", "--porcelain"));
    }

    private static Task<HttpResponseMessage> Edit(HttpClient client, string version, string action, string fields)
    {
        return client.PostAsync("/api/backlog/change", PushTestData.Json(
            "{\"project\":\"factory\",\"version\":\"" + version + "\",\"action\":\"" + action + "\","
            + fields.Replace("{sv}", FiveVersion, StringComparison.Ordinal) + "}"));
    }
}
