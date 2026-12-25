using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace RoomKit.Tests;

/// <summary>A GitHub backlog in the weekly plan (ControlRoom's <c>WeekApiTests.Github</c>, ported as reader tests):
/// <see cref="WeekPlanReader.Answer(string, DateOnly, GithubBacklogs, CancellationToken)"/> over one
/// <see cref="GithubBacklogs"/> snapshot. Each test has its own temp root with the GitHub project <c>Gh</c> (a
/// <c>"backlog": "github"</c> row and a stale <c>backlog.md</c> that must never show) and the file project
/// <c>Plain</c>, and a fixed day. The snapshots are built in memory (<c>Ready</c> from
/// <see cref="GithubBacklogWatcher.Parse"/> of show JSON, <c>Loading</c> or <c>Failed</c>), or taken from a sample app
/// whose fake job.py prints the show JSON; nothing runs python or reaches the network.</summary>
public sealed class WeekGithubTests : IDisposable
{
    private const string Project = "Gh";

    private const string FileProject = "Plain";

    private const string StaleBacklog =
        "# Backlog\n\n- [ ] [#90](backlog/090-stale-file-item.md) Stale file item\n"
        + "- [h] [#91](backlog/091-stale-task.md) Stale task\n";

    private const string FileBacklog =
        "# Backlog\n\n- [ ] [#1](backlog/001-plain-item.md) Plain item\n"
        + "- [h] [#2](backlog/002-plain-task.md) Plain task\n";

    private const string GhRow =
        "\"Gh\":{\"merge\":\"pr\",\"backlog\":\"github\",\"backlogRepo\":\"o/backlog\",\"backlogProject\":2}";

    private const string PlainRow = "\"Plain\":{\"merge\":\"local\"}";

    private const string Gh4Plan =
        "{\"format\":1,\"week\":{\"from\":\"2026-12-01\",\"to\":\"2026-12-07\"},\"goals\":[],"
        + "\"tasks\":[{\"text\":\"Four\",\"owner\":\"you\",\"ref\":\"Gh#4\"},"
        + "{\"text\":\"P\",\"owner\":\"factory\",\"ref\":\"Plain#1\"}],\"releases\":[]}";

    private const string Plan =
        "{\"format\":1,\"week\":{\"from\":\"2026-12-01\",\"to\":\"2026-12-07\"},\"goals\":[],"
        + "\"tasks\":["
        + "{\"text\":\"One\",\"owner\":\"factory\",\"ref\":\"Gh#1\"},"
        + "{\"text\":\"Two\",\"owner\":\"factory\",\"ref\":\"Gh#2\"},"
        + "{\"text\":\"Five\",\"owner\":\"factory\",\"ref\":\"Gh#5\"},"
        + "{\"text\":\"Hand\",\"owner\":\"you\",\"ref\":\"Gh#3\"},"
        + "{\"text\":\"Stale\",\"owner\":\"factory\",\"ref\":\"Gh#90\"}"
        + "],\"releases\":[]}";

    private const string PlainPlan =
        "{\"format\":1,\"week\":{\"from\":\"2026-12-01\",\"to\":\"2026-12-07\"},\"goals\":[],"
        + "\"tasks\":[{\"text\":\"P\",\"owner\":\"factory\",\"ref\":\"Plain#1\"}],\"releases\":[]}";

    /// <summary>The factory's own GitHub backlog (job.py's <c>github_row("factory")</c>): item 7 is on GitHub, item 8
    /// only in the factory's frozen <c>backlog.md</c> (develop dir and root), which also has a stale item 7.</summary>
    private const string FactoryPlan =
        "{\"format\":1,\"week\":{\"from\":\"2026-12-01\",\"to\":\"2026-12-07\"},\"goals\":[],"
        + "\"tasks\":[{\"text\":\"Seven\",\"owner\":\"factory\",\"ref\":\"factory#7\"},"
        + "{\"text\":\"Eight\",\"owner\":\"you\",\"ref\":\"factory#8\"}],\"releases\":[]}";

    private const string FactoryFileBacklog =
        "# Backlog\n\n- [ ] [#7](backlog/007-stale-seven.md) Stale seven\n"
        + "- [h] [#8](backlog/008-file-only.md) File only\n";

    private const string FactoryGithubRow = "\"factory\":{\"merge\":\"local\",\"backlog\":\"github\","
        + "\"backlogRepo\":\"o/factory-backlog\",\"backlogProject\":3}";

    private static readonly string GhItems =
        GithubBacklogTests.Item(1, " ", "First open")
        + "," + GithubBacklogTests.Item(2, " ", "Second open", after: "#1", category: "bug")
        + "," + GithubBacklogTests.Item(3, "h", "Hand task")
        + "," + GithubBacklogTests.Item(4, "?", "Proposal")
        + "," + GithubBacklogTests.Item(5, "x", "Done thing", category: "bug", job: "5-done-thing");

    private static readonly string FactoryItems =
        GithubBacklogTests.Item(6, " ", "Factory open") + "," + GithubBacklogTests.Item(7, "?", "Factory proposal");

    private static readonly GithubBacklog Failed =
        new(GithubReadState.Failed, null, null, "boom-marker https://github.com/o/backlog");

    private readonly TempFactoryRoot root = new();

    public WeekGithubTests()
    {
        root.AddProject(Project, StaleBacklog);
        root.AddProject(FileProject, FileBacklog);
        root.WriteProjectsJson("{" + GhRow + "," + PlainRow + "}\n");
    }

    public void Dispose()
    {
        root.Dispose();
    }

    /// <summary>The show JSON of <paramref name="project"/> with <paramref name="items"/>.</summary>
    private static string ShowJson(string project, string items)
    {
        return "{\"project\":\"" + project + "\",\"fetched\":\"2026-12-03T12:00:00Z\",\"items\":[" + items
            + "],\"stop\":null}";
    }

    /// <summary>A ready state from the show JSON, as the watcher keeps it.</summary>
    private static GithubBacklog Ready(string project, string items)
    {
        (Backlog backlog, string version) = GithubBacklogWatcher.Parse(ShowJson(project, items))!.Value;
        return new GithubBacklog(GithubReadState.Ready, backlog, version, null);
    }

    private static GithubBacklogs Snapshot(params (string Project, GithubBacklog State)[] states)
    {
        return new GithubBacklogs(states.ToDictionary(state => state.Project, state => state.State,
            StringComparer.Ordinal));
    }

    private static GithubBacklogs GhReady => Snapshot((Project, Ready(Project, GhItems)));

    private WeekPlanReader Reader(string plan, string? developDir = null)
    {
        WeekPlanReaderTests.AddPlan(root.Path, WeekPlanReaderTests.WeekTwo, plan);
        return new WeekPlanReader(
            root.Path, null, developDir ?? Path.Combine(root.Path, "no-develop"), WeekPlanReaderTests.Jobs);
    }

    private static async Task<WeekTask[]> Tasks(WeekPlanReader reader, GithubBacklogs? github)
    {
        WeekAnswer answer = await reader.Answer(null, WeekPlanReaderTests.InWeekTwo, github);
        Assert.True(answer.StatusCode == 200, answer.ErrorBody);
        return [.. answer.Response!.Plan!.Tasks];
    }

    private static async Task AssertBody(WeekPlanReader reader, GithubBacklogs github, string expected)
    {
        WeekAnswer answer = await reader.Answer(null, WeekPlanReaderTests.InWeekTwo, github);
        Assert.Equal(502, answer.StatusCode);
        Assert.Equal(expected, answer.ErrorBody);
        Assert.Null(answer.Response);
    }

    /// <summary>AC-1: open, blocked waiting on <c>Gh#1</c>, done with its title, waiting, and the stale file's
    /// <c>Gh#90</c> missing.</summary>
    [Fact]
    public async Task Refs_ResolveFromTheGithubBacklog()
    {
        WeekTask[] tasks = await Tasks(Reader(Plan), GhReady);

        Assert.Equal("open", tasks[0].Status);
        Assert.Equal("First open", tasks[0].Item!.Title);
        Assert.Equal("blocked", tasks[1].Status);
        Assert.Equal(["Gh#1"], tasks[1].WaitsFor);
        Assert.Equal("done", tasks[2].Status);
        Assert.Equal("Done thing", tasks[2].Item!.Title);
        Assert.Equal("x", tasks[2].Item!.Mark);
        Assert.Equal("waiting", tasks[3].Status);
        Assert.Equal("missing", tasks[4].Status);
        Assert.Null(tasks[4].Item);
    }

    /// <summary>AC-6: the item lines as job.py's <c>ghbacklog.item_line</c> renders them, in row order (not grouped
    /// by mark); a row without a number is skipped.</summary>
    [Fact]
    public void GithubItems_RendersEachNumberedRowLikeJobPy()
    {
        string items = GithubBacklogTests.Item(5, "x", "Done thing", job: "5-done-thing")
            + "," + GithubBacklogTests.Item(2, " ", "Second open", after: "#1; Plain#2")
            + "," + GithubBacklogTests.Item(6, "x", "Done without job");
        GithubBacklog state = Ready(Project, items);
        Backlog withUnnumbered = state.Backlog! with
        {
            Open = [.. state.Backlog!.Open, new BacklogEntry("No number", "", null, " ") { Line = 99 }],
        };

        List<(string Mark, string Text)> listed = WeekResolver.GithubItems(state with { Backlog = withUnnumbered });

        Assert.Equal(
            [
                ("x", "[#5](backlog/005-done-thing.md) Done thing → 5-done-thing"),
                (" ", "[#2](backlog/002-second-open.md) Second open (after: #1; Plain#2)"),
                ("x", "[#6](backlog/006-done-without-job.md) Done without job"),
            ],
            listed);
        Assert.Throws<InvalidDataException>(() => WeekResolver.GithubItems(GithubBacklog.Loading));
        Assert.Throws<InvalidDataException>(() => WeekResolver.GithubItems(Failed));
    }

    /// <summary>AC-2: the project's backlog not read yet.</summary>
    [Fact]
    public async Task ALoadingBacklog_Is502WeekFailedLoading()
    {
        await AssertBody(Reader(Plan), Snapshot((Project, GithubBacklog.Loading)), WeekPlanReader.LoadingBody);
        Assert.Equal("{\"error\":\"week_failed\",\"reason\":\"loading\"}", WeekPlanReader.LoadingBody);
    }

    /// <summary>AC-2: a GitHub row the snapshot does not list counts as loading (the snapshot's own rule).</summary>
    [Fact]
    public async Task AGithubRowMissingFromTheSnapshot_IsLoading()
    {
        await AssertBody(Reader(Plan), Snapshot(), WeekPlanReader.LoadingBody);
    }

    /// <summary>AC-2, AC-9: the last read failed; its error text, URL and repo name never reach the body.</summary>
    [Fact]
    public async Task AFailedBacklog_Is502WeekFailedGithubFailed()
    {
        WeekAnswer answer = await Reader(Plan).Answer(null, WeekPlanReaderTests.InWeekTwo, Snapshot((Project, Failed)));

        Assert.Equal(502, answer.StatusCode);
        Assert.Equal(WeekPlanReader.GithubFailedBody, answer.ErrorBody);
        Assert.Equal("{\"error\":\"week_failed\",\"reason\":\"github_failed\"}", answer.ErrorBody);
        foreach (string secret in new[] { "boom-marker", "https://", "github.com", "o/backlog", root.Path })
        {
            Assert.DoesNotContain(secret, answer.ErrorBody, StringComparison.Ordinal);
        }
    }

    /// <summary>AC-2: one loading and one failed GitHub project in the same plan: failed wins.</summary>
    [Fact]
    public async Task OneLoadingAndOneFailedProject_GivesGithubFailed()
    {
        root.AddProject("Hub", null);
        root.WriteProjectsJson("{" + GhRow + "," + PlainRow + ",\"Hub\":{\"backlog\":\"github\"}}\n");
        string plan = "{\"format\":1,\"week\":{\"from\":\"2026-12-01\",\"to\":\"2026-12-07\"},\"goals\":[],"
            + "\"tasks\":[{\"text\":\"A\",\"owner\":\"you\",\"ref\":\"Gh#1\"},"
            + "{\"text\":\"B\",\"owner\":\"you\",\"ref\":\"Hub#1\"}],\"releases\":[]}";
        WeekPlanReader reader = Reader(plan);

        await AssertBody(reader, Snapshot((Project, GithubBacklog.Loading), ("Hub", Failed)),
            WeekPlanReader.GithubFailedBody);
        await AssertBody(reader, Snapshot((Project, Failed), ("Hub", GithubBacklog.Loading)),
            WeekPlanReader.GithubFailedBody);
    }

    /// <summary>AC-2: a plan that reads no GitHub backlog answers while one loads.</summary>
    [Fact]
    public async Task APlanWithoutGithubRefs_StillResolvesWhileTheBacklogLoads()
    {
        WeekTask[] tasks = await Tasks(Reader(PlainPlan), Snapshot((Project, GithubBacklog.Loading)));

        Assert.Equal("Plain item", tasks[0].Item!.Title);
    }

    [Theory]
    [InlineData(null, "loading", "loading")]
    [InlineData("loading", "loading", "loading")]
    [InlineData(null, "github_failed", "github_failed")]
    [InlineData("loading", "github_failed", "github_failed")]
    [InlineData("github_failed", "loading", "github_failed")]
    public void BothReasons_GiveGithubFailed(string? current, string next, string expected)
    {
        Assert.Equal(expected, WeekResolver.StrongerReason(current, next));
    }

    /// <summary>AC-3, AC-9: three snapshots of the same plan: loading, then failed, then ready.</summary>
    [Fact]
    public async Task Gh4_IsLoadingThenFailedThenReady()
    {
        WeekPlanReader reader = Reader(Gh4Plan);

        await AssertBody(reader, Snapshot((Project, GithubBacklog.Loading)), WeekPlanReader.LoadingBody);
        await AssertBody(reader, Snapshot((Project, Failed)), WeekPlanReader.GithubFailedBody);
        WeekTask[] tasks = await Tasks(reader, GhReady);

        Assert.Equal("Proposal", tasks[0].Item!.Title);
        Assert.Equal("?", tasks[0].Item!.Mark);
        Assert.Equal("Plain item", tasks[1].Item!.Title);
    }

    /// <summary>AC-7: a plan that breaks the rules is the plain failure, not a reason.</summary>
    [Fact]
    public async Task ABrokenPlan_IsThePlainWeekFailedWhileTheBacklogLoads()
    {
        WeekPlanReader reader = Reader("{\"format\":1,\"tasks\":");

        await AssertBody(reader, Snapshot((Project, GithubBacklog.Loading)), WeekPlanReader.FailedBody);
    }

    /// <summary>AC-7: another project's unreadable <c>backlog.md</c> is the plain failure, not a reason.</summary>
    [Fact]
    public async Task AnotherUnreadableBacklog_IsThePlainWeekFailedWhileTheBacklogLoads()
    {
        string file = Path.Combine(root.Path, FileProject, "backlog.md");
        File.Delete(file);
        Directory.CreateDirectory(file);
        WeekPlanReader reader = Reader(Gh4Plan);

        await AssertBody(reader, Snapshot((Project, GithubBacklog.Loading)), WeekPlanReader.FailedBody);
    }

    /// <summary>AC-5: without a snapshot (the old overload, or <c>null</c>) a GitHub row has no backlog: its refs are
    /// <c>missing</c> and the answer is 200, the same for both.</summary>
    [Fact]
    public async Task WithoutASnapshot_GithubRefsAreMissingAsBefore()
    {
        WeekPlanReader reader = Reader(Plan);

        WeekAnswer old = await reader.Answer(null, WeekPlanReaderTests.InWeekTwo);
        WeekAnswer withNull = await reader.Answer(null, WeekPlanReaderTests.InWeekTwo, null);

        Assert.Equal(200, old.StatusCode);
        Assert.All(old.Response!.Plan!.Tasks, task => Assert.Equal("missing", task.Status));
        Assert.Equal(JsonSerializer.Serialize(old), JsonSerializer.Serialize(withNull));
    }

    /// <summary>AC-5: the parity case's root without a snapshot: <c>Gh#n</c> tasks are <c>missing</c>.</summary>
    [Fact]
    public async Task TheGithubCaseWithoutASnapshot_HasMissingGithubTasks()
    {
        using TempFactoryRoot caseRoot = new();
        RepoCopy.CopyFolder(Path.Combine(WeekParityTests.CasesFolder, "github", "root"), caseRoot.Path);
        WeekPlanReader reader = new(caseRoot.Path, null, Path.Combine(caseRoot.Path, "no-develop"),
            WeekParityTests.FactoryJobs);

        WeekAnswer old = await reader.Answer("202649", WeekParityTests.Today);
        WeekAnswer withNull = await reader.Answer("202649", WeekParityTests.Today, null);

        Assert.Equal(200, old.StatusCode);
        WeekTask[] github = [.. old.Response!.Plan!.Tasks
            .Where(task => task.Ref?.StartsWith("Gh#", StringComparison.Ordinal) == true)];
        Assert.Equal(9, github.Length);
        Assert.All(github, task => Assert.Equal("missing", task.Status));
        Assert.Equal(JsonSerializer.Serialize(old), JsonSerializer.Serialize(withNull));
    }

    /// <summary>AC-8: the answer reads GitHub only from the snapshot it was given: the fake job.py's show count is
    /// the same before and after two answers, and the ref resolved.</summary>
    [Fact]
    public async Task Answer_NeverStartsJobPyOrReadsTheWatcher()
    {
        await using SampleServerFactory factory = new(root.Path);
        factory.JobPy.Respond = GithubBacklogTests.Show(ShowJson(Project, GhItems));
        using HttpClient client = await factory.TokenClient();
        GithubBacklogReader github = factory.Services.GetRequiredService<GithubBacklogReader>();
        FakeJobPy.WaitUntil(() => github.State(Project).IsReady, "the project reads IsReady");
        GithubBacklogs snapshot = github.Snapshot();
        int shows = factory.JobPy.Shows;
        WeekPlanReader reader = Reader(Plan);

        WeekTask[] first = await Tasks(reader, snapshot);
        WeekTask[] second = await Tasks(reader, snapshot);

        Assert.Equal(shows, factory.JobPy.Shows);
        Assert.Equal("First open", first[0].Item!.Title);
        Assert.Equal("First open", second[0].Item!.Title);
        await factory.Stop();
    }

    /// <summary>A root with <see cref="FactoryPlan"/>, the factory's <c>backlog.md</c> in the develop dir
    /// (<c>.develop</c>) and in the root, and <paramref name="factoryRow"/> (or none) in <c>projects.json</c>; returns
    /// the reader and the develop dir's backlog file.</summary>
    private (WeekPlanReader Reader, string DevelopBacklog) FactoryReader(string? factoryRow)
    {
        root.WriteProjectsJson("{" + GhRow + "," + PlainRow + (factoryRow is null ? "" : "," + factoryRow) + "}\n");
        File.WriteAllText(Path.Combine(root.Path, "factory", "backlog.md"), FactoryFileBacklog);
        string developFactory = Path.Combine(root.Path, ".develop", "factory");
        Directory.CreateDirectory(developFactory);
        string developBacklog = Path.Combine(developFactory, "backlog.md");
        File.WriteAllText(developBacklog, FactoryFileBacklog);
        return (Reader(FactoryPlan, Path.Combine(root.Path, ".develop")), developBacklog);
    }

    private static GithubBacklogs FactoryReady => Snapshot(
        (Project, Ready(Project, GhItems)), (FactoryBacklog.Name, Ready(FactoryBacklog.Name, FactoryItems)));

    /// <summary>AC-7: with the factory's github row a <c>factory#n</c> ref takes the GitHub item's title and mark, and
    /// a number only in the factory's <c>backlog.md</c> is <c>missing</c>.</summary>
    [Fact]
    public async Task FactoryRefs_ResolveFromTheFactoryGithubBacklog()
    {
        (WeekPlanReader reader, _) = FactoryReader(FactoryGithubRow);

        WeekTask[] tasks = await Tasks(reader, FactoryReady);

        Assert.Equal("Factory proposal", tasks[0].Item!.Title);
        Assert.Equal("?", tasks[0].Item!.Mark);
        Assert.Equal("missing", tasks[1].Status);
        Assert.Null(tasks[1].Item);
    }

    /// <summary>AC-7: the factory's <c>backlog.md</c> in the develop dir is a folder (an unreadable backlog if it were
    /// read), and the answer is still 200; no factory <c>backlog.md</c> is ever read.</summary>
    [Fact]
    public async Task FactoryGithubRow_NeverReadsTheFactoryFile()
    {
        (WeekPlanReader reader, string developBacklog) = FactoryReader(FactoryGithubRow);
        File.Delete(developBacklog);
        Directory.CreateDirectory(developBacklog);
        List<string> reads = [];
        reader.OnRead = reads.Add;

        WeekTask[] tasks = await Tasks(reader, FactoryReady);

        Assert.Equal("Factory proposal", tasks[0].Item!.Title);
        string factoryFile = Path.Combine("factory", "backlog.md");
        Assert.DoesNotContain(reads, path => path.EndsWith(factoryFile, StringComparison.Ordinal));
    }

    /// <summary>AC-7: the factory's GitHub backlog loading, then failed, then ready.</summary>
    [Fact]
    public async Task FactoryGithubBacklog_IsLoadingThenFailedThenReady()
    {
        (WeekPlanReader reader, _) = FactoryReader(FactoryGithubRow);
        GithubBacklog gh = Ready(Project, GhItems);

        await AssertBody(reader, Snapshot((Project, gh), (FactoryBacklog.Name, GithubBacklog.Loading)),
            WeekPlanReader.LoadingBody);
        await AssertBody(reader, Snapshot((Project, gh), (FactoryBacklog.Name, Failed)),
            WeekPlanReader.GithubFailedBody);
        WeekTask[] tasks = await Tasks(reader, FactoryReady);

        Assert.Equal("Factory proposal", tasks[0].Item!.Title);
    }

    /// <summary>AC-7: without a factory github row (no <c>factory</c> key, or a row that is not github) a
    /// <c>factory#n</c> ref resolves from the develop dir's <c>backlog.md</c> as before, even when the snapshot has a
    /// factory entry.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("\"factory\":{\"merge\":\"local\"}")]
    [InlineData("\"factory\":{\"merge\":\"local\",\"backlog\":\"file\"}")]
    public async Task WithoutAFactoryGithubRow_TheFactoryFileIsRead(string? factoryRow)
    {
        (WeekPlanReader reader, string developBacklog) = FactoryReader(factoryRow);
        List<string> reads = [];
        reader.OnRead = reads.Add;

        WeekTask[] tasks = await Tasks(reader, FactoryReady);

        Assert.Equal("Stale seven", tasks[0].Item!.Title);
        Assert.Equal(" ", tasks[0].Item!.Mark);
        Assert.Equal("File only", tasks[1].Item!.Title);
        Assert.Equal("h", tasks[1].Item!.Mark);
        Assert.Contains(developBacklog, reads);
    }

    /// <summary>The resolved JSON of a ready snapshot keeps the stale file out (the item JSON holds the GitHub
    /// title).</summary>
    [Fact]
    public async Task Resolve_OverTheSnapshotNeverShowsTheStaleFile()
    {
        WeekPlanReader reader = Reader(Plan);

        (JsonObject plan, string? reason) = (await reader.Resolve("202649", WeekReads.None, GhReady))!.Value;

        Assert.Null(reason);
        Assert.DoesNotContain("Stale file item", plan.ToJsonString(), StringComparison.Ordinal);
    }
}
