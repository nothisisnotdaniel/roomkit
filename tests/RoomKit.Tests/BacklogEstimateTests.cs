using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RoomKit.Tests;

/// <summary>AC-3, AC-7, AC-9 and the rules behind AC-1 and AC-2: the backlogs endpoint's <c>estimate</c>, the
/// <see cref="FactoryModule.EstimateStateFile"/> setting, the job.py helpers one by one, the GitHub story lookup,
/// links, caps and non-regular files, and that the estimate code starts no process and writes nothing. Each test
/// has its own temp root.</summary>
public sealed class BacklogEstimateTests : IDisposable
{
    private const string Project = "Alpha";

    private const string Backlog =
        "- [ ] [#1](backlog/001-a.md) A\n- [?] [#2](backlog/001-a.md) B\n- [h] [#3](backlog/001-a.md) C\n"
        + "- [x] [#4](backlog/001-a.md) D\n- [ ] Free: text\n";

    private readonly TempFactoryRoot root = new();

    private readonly string sampleJobs;

    public BacklogEstimateTests()
    {
        string folder = root.AddProject(Project, Backlog);
        TempFactoryRoot.AddStory(folder, "001-a.md", "Category: feature\n");
        sampleJobs = Path.Combine(root.Path, "work", "jobs");
    }

    public void Dispose()
    {
        root.Dispose();
    }

    [Fact]
    public async Task Endpoint_FillsOpenAndApprovalEntries()
    {
        EstimateCacheTests.WriteJob(sampleJobs, "a1", "2026-03-01T10:10:00Z");
        EstimateCacheTests.WriteJob(sampleJobs, "a2", "2026-03-01T10:30:00Z");

        JsonObject alpha = await Alpha("state.json");

        JsonObject open = (JsonObject)alpha["open"]!.AsArray().Single(entry => (int?)entry!["number"] == 1)!;
        JsonNode estimate = open["estimate"]!;
        Assert.Equal("all", (string)estimate["group"]!);
        Assert.Equal(2, (int)estimate["jobs"]!);
        Assert.Equal(0, (int)estimate["waitsIncluded"]!);
        Assert.Equal(900, (long)estimate["runtime"]!["p25"]!);
        Assert.Equal(1200, (long)estimate["runtime"]!["median"]!);
        Assert.Equal(1500, (long)estimate["runtime"]!["p75"]!);
        Assert.Null(estimate["tokens"]);
        Assert.Equal("all", (string)alpha["approval"]![0]!["estimate"]!["group"]!);
        Assert.Null(alpha["user"]![0]!["estimate"]);
        Assert.Null(alpha["done"]![0]!["estimate"]);
        Assert.All(alpha["open"]!.AsArray().Where(entry => entry!["number"] is null), entry => Assert.Null(entry!["estimate"]));
    }

    [Fact]
    public async Task Endpoint_NoPastJob_IsNull()
    {
        Directory.CreateDirectory(sampleJobs);

        JsonObject alpha = await Alpha("state.json");

        Assert.All(alpha["open"]!.AsArray(), entry => Assert.Null(entry!["estimate"]));
    }

    [Fact]
    public async Task Endpoint_WithoutSetting_IsNullAndReadsNoJob()
    {
        EstimateCacheTests.WriteJob(sampleJobs, "a1", "2026-03-01T10:10:00Z");

        await using SampleServerFactory factory = new(root.Path);
        JsonObject alpha = await Alpha(factory);

        Assert.All(alpha["open"]!.AsArray().Concat(alpha["approval"]!.AsArray()), entry => Assert.Null(entry!["estimate"]));
        Assert.Equal(0, factory.Services.GetRequiredService<EstimateCache>().Builds);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("/state.json")]
    public void Setting_RefusesNonPlainNames(string name)
    {
        Assert.Throws<ArgumentException>(() => new FactoryModule(SampleRoom.Jobs) { EstimateStateFile = name });
    }

    [Fact]
    public void Setting_DefaultsToOff()
    {
        Assert.Null(new FactoryModule(SampleRoom.Jobs).EstimateStateFile);
        Assert.Equal("state.json", new FactoryModule(SampleRoom.Jobs) { EstimateStateFile = "state.json" }.EstimateStateFile);
    }

    [Theory]
    [InlineData(new long[] { 7 }, 7, 7, 7)]
    [InlineData(new long[] { 1, 2 }, 1, 2, 2)]
    [InlineData(new long[] { 7, 10, 30 }, 9, 10, 20)]
    [InlineData(new long[] { 30, 7, 10, 0 }, 5, 9, 15)]
    public void Quantile_IsLinearRoundedHalfUp(long[] values, long p25, long median, long p75)
    {
        List<BigInteger> ordered = [.. values.Select(value => new BigInteger(value)).Order()];

        Assert.Equal(p25, EstimateRules.Quantile(ordered, 0.25));
        Assert.Equal(median, EstimateRules.Quantile(ordered, 0.5));
        Assert.Equal(p75, EstimateRules.Quantile(ordered, 0.75));
    }

    [Theory]
    [InlineData("2026-03-01T10:00:00Z", "2026-03-01T10:00:00")]
    [InlineData("2026-3-1T1:2:3Z", "2026-03-01T01:02:03")]
    [InlineData("2026-03- 1t10:00:00z", "2026-03-01T10:00:00")]
    [InlineData("2026-02-29T10:00:00Z", null)]
    [InlineData("2026-13-01T10:00:00Z", null)]
    [InlineData("2026-03-01T10:00:60Z", null)]
    [InlineData("2026-03-01T24:00:00Z", null)]
    [InlineData("2026-03-01 10:00:00Z", null)]
    [InlineData("2026-03-01T10:00:00", null)]
    [InlineData("0000-03-01T10:00:00Z", null)]
    [InlineData("2026-03-01T10:00:00Z ", null)]
    public void ParseStamp_FollowsStrptime(string text, string? expected)
    {
        DateTime? parsed = EstimateRules.ParseStamp(JsonValue.Create(text));

        Assert.Equal(expected, parsed?.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ParseStamp_RefusesNonStrings()
    {
        Assert.Null(EstimateRules.ParseStamp(JsonValue.Create(5)));
        Assert.Null(EstimateRules.ParseStamp(null));
    }

    [Theory]
    [InlineData("5", "5")]
    [InlineData("-3", "-3")]
    [InlineData("12345678901234567890123", "12345678901234567890123")]
    [InlineData("1.0", null)]
    [InlineData("1e2", null)]
    [InlineData("true", null)]
    [InlineData("\"5\"", null)]
    [InlineData("null", null)]
    public void Integer_IsPythonInt(string json, string? expected)
    {
        Assert.Equal(expected, EstimateRules.Integer(JsonNode.Parse(json))?.ToString());
    }

    [Theory]
    [InlineData("Category: feature\n", "feature")]
    [InlineData("# T\nCategory:\t Feature \n", "Feature")]
    [InlineData("Category:\n", null)]
    [InlineData("## What\nCategory: bug\n", null)]
    [InlineData("category: bug\n", null)]
    [InlineData(" Category: bug\n", null)]
    [InlineData("intro\u2028Category: bug", "bug")]
    [InlineData("Category: a\nCategory: b\n", "a")]
    public void StoryCategory_FollowsJobPy(string text, string? expected)
    {
        Assert.Equal(expected, EstimateRules.StoryCategory(text));
    }

    [Theory]
    [InlineData("git@example.invalid:team/records.git", true)]
    [InlineData("https://example.invalid/records.git", true)]
    [InlineData("", false)]
    [InlineData("-upload-pack=x", false)]
    [InlineData("ext::sh -c x", false)]
    [InlineData("a b", false)]
    [InlineData("a\u200bb", false)]
    public void GoodRemote_FollowsJobPy(string remote, bool good)
    {
        Assert.Equal(good, EstimateRules.GoodRemote(remote));
    }

    [Theory]
    [InlineData("Add a weekly plan view", "add-a-weekly-plan-view")]
    [InlineData("One two three four five six seven", "one-two-three-four-five-six")]
    [InlineData("!!!", "item")]
    [InlineData("C# backlog: estimate", "c-backlog-estimate")]
    public void Slug_FollowsGhbacklog(string title, string slug)
    {
        Assert.Equal(slug, EstimateRules.Slug(title));
    }

    [Fact]
    public void Tokens_SumPositiveIntegersOnly()
    {
        JsonObject job = (JsonObject)JsonNode.Parse(
            "{\"tokens\": {\"a\": {\"input\": 3, \"cacheRead\": 4, \"output\": 5}, \"b\": {\"input\": -1, \"output\": "
            + "true, \"cacheRead\": 2.0}, \"c\": 9}}")!;

        Assert.Equal(new BigInteger(12), EstimateRules.Tokens(job));
        Assert.Null(EstimateRules.Tokens((JsonObject)JsonNode.Parse("{\"tokens\": {}}")!));
        Assert.Null(EstimateRules.Tokens((JsonObject)JsonNode.Parse("{\"tokens\": [1]}")!));
    }

    [Fact]
    public void StateObject_RefusesBomBadUtf8AndNonObjects()
    {
        Assert.NotNull(EstimateRules.StateObject("{\"a\": 1}"u8.ToArray()));
        Assert.Null(EstimateRules.StateObject([0xEF, 0xBB, 0xBF, .. "{}"u8.ToArray()]));
        Assert.Null(EstimateRules.StateObject([(byte)'"', 0xFF, (byte)'"']));
        Assert.Null(EstimateRules.StateObject("[1]"u8.ToArray()));
        Assert.Null(EstimateRules.StateObject("{\"a\": NaN}"u8.ToArray()));
    }

    [Fact]
    public void Github_CategoryComesFromTheWatchersStory()
    {
        BacklogEntry entry = new("Weekly plan view", "", 7, " ") { Line = 0 };
        GithubBacklog state = new(GithubReadState.Ready, new Backlog([entry], [], [], []), "v1", null)
        {
            Stories = new GithubStories(new Dictionary<int, string> { [7] = "Category: feature\n" }, [(7, "Category: feature\n")]),
        };
        GithubBacklogs github = new(new Dictionary<string, GithubBacklog> { ["Gh"] = state });
        root.AddProject("Gh", null);
        EstimateReader reader = new(root.Path, "factory/jobs", "state.json", null, null, github);

        Assert.Equal("backlog/007-weekly-plan-view.md", EstimateReader.StoryLink(entry));
        Assert.Equal("feature", reader.Category("Gh", "backlog/007-weekly-plan-view.md"));
        Assert.Null(reader.Category("Gh", "backlog/008-other.md"));
        EstimateRow row = Assert.Single(reader.Estimates([]), row => row.Project == "Gh");
        Assert.Equal(("feature", BacklogEstimate.NoneGroup), (row.Category, row.Estimate.Group));
    }

    [UnixFact]
    public void Links_AreNotFollowed()
    {
        string jobs = Path.Combine(root.Path, "factory", "jobs");
        string elsewhere = Path.Combine(root.Path, "elsewhere");
        EstimateCacheTests.WriteJob(elsewhere, "real", "2026-03-01T10:10:00Z");
        Directory.CreateDirectory(jobs);
        Directory.CreateSymbolicLink(Path.Combine(jobs, "linked-folder"), Path.Combine(elsewhere, "real"));
        Directory.CreateDirectory(Path.Combine(jobs, "linked-state"));
        File.CreateSymbolicLink(
            Path.Combine(jobs, "linked-state", "state.json"), Path.Combine(elsewhere, "real", "state.json"));
        string story = Path.Combine(root.Path, Project, "backlog", "001-a.md");
        File.Move(story, Path.Combine(elsewhere, "story.md"));
        File.CreateSymbolicLink(story, Path.Combine(elsewhere, "story.md"));

        EstimateReader reader = Reader();

        Assert.Empty(reader.History());
        Assert.Null(reader.Category(Project, "backlog/001-a.md"));
    }

    [UnixFact]
    public void LinkedJobsFolder_IsNotRead()
    {
        string elsewhere = Path.Combine(root.Path, "elsewhere");
        EstimateCacheTests.WriteJob(elsewhere, "real", "2026-03-01T10:10:00Z");
        Directory.CreateDirectory(Path.Combine(root.Path, "factory"));
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "factory", "jobs"), elsewhere);

        Assert.Empty(Reader().History());
    }

    [Fact]
    public void RealFactoryFolder_JobsAreRead()
    {
        EstimateCacheTests.WriteJob(Path.Combine(root.Path, "factory", "jobs"), "real", "2026-03-01T10:10:00Z");

        EstimateReader reader = Reader();

        Assert.NotNull(reader.RootJobs());
        Assert.Single(reader.History());
    }

    [UnixFact]
    public void LinkedFactoryFolder_IsNotRead()
    {
        using TempFactoryRoot outside = new();
        EstimateCacheTests.WriteJob(Path.Combine(outside.Path, "factory", "jobs"), "real", "2026-03-01T10:10:00Z");
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "factory"), Path.Combine(outside.Path, "factory"));

        EstimateReader reader = Reader();

        Assert.Null(reader.RootJobs());
        Assert.Empty(reader.History());
        Assert.Empty(reader.JobFolders());
    }

    [UnixFact]
    public void LinkedFactoryFolder_EstimatesStillComeBackWithoutTheJobs()
    {
        using TempFactoryRoot outside = new();
        using TempFactoryRoot records = new();
        string factory = Path.Combine(outside.Path, "factory");
        EstimateCacheTests.WriteJob(Path.Combine(factory, "jobs"), "real", "2026-03-01T10:10:00Z");
        File.WriteAllText(Path.Combine(factory, "backlog.md"), "- [ ] [#7](backlog/007-f.md) F\n");
        WriteRecords(factory, records.Path, "r1");
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "factory"), factory);

        EstimateReader reader = Reader(records.Path);
        List<PastJob> history = reader.History();
        List<EstimateRow> rows = reader.Estimates(history);

        Assert.Empty(history);
        Assert.Null(reader.RecordsJobs());
        Assert.Contains(rows, row => row.Project == "factory" && row.Item == 7);
        Assert.Equal([1L, 2L], rows.Where(row => row.Project == Project).Select(row => row.Item));
        Assert.All(rows, row => Assert.Equal(BacklogEstimate.NoneGroup, row.Estimate.Group));
        Assert.Equal(rows.Count, reader.Estimates([]).Count);
    }

    [UnixFact]
    public void LinkedJobsFolder_RecordsCloneJobsStillCount()
    {
        using TempFactoryRoot outside = new();
        using TempFactoryRoot records = new();
        EstimateCacheTests.WriteJob(Path.Combine(outside.Path, "jobs"), "real", "2026-03-01T10:10:00Z");
        string factory = Path.Combine(root.Path, "factory");
        Directory.CreateDirectory(factory);
        WriteRecords(factory, records.Path, "r1");
        Directory.CreateSymbolicLink(Path.Combine(factory, "jobs"), Path.Combine(outside.Path, "jobs"));

        EstimateReader reader = Reader(records.Path);

        Assert.Null(reader.RootJobs());
        (string id, string _) = Assert.Single(reader.JobFolders());
        Assert.Equal("r1", id);
        Assert.Single(reader.History());
    }

    [UnixFact]
    public void FactoryFolderSwappedForALinkAfterTheListing_IsNotRead()
    {
        using TempFactoryRoot outside = new();
        string factory = Path.Combine(root.Path, "factory");
        EstimateCacheTests.WriteJob(Path.Combine(factory, "jobs"), "real", "2026-03-01T10:10:00Z");
        EstimateReader reader = Reader();
        List<(string Id, string Folder)> folders = reader.JobFolders();
        Assert.Single(folders);

        Directory.Move(factory, Path.Combine(outside.Path, "factory"));
        Directory.CreateSymbolicLink(factory, Path.Combine(outside.Path, "factory"));

        Assert.Empty(reader.History(folders));
    }

    [UnixFact]
    public void JobsFolderSwappedForALinkAfterTheListing_RecordsCloneJobStillCounts()
    {
        using TempFactoryRoot outside = new();
        using TempFactoryRoot records = new();
        string factory = Path.Combine(root.Path, "factory");
        string jobs = Path.Combine(factory, "jobs");
        EstimateCacheTests.WriteJob(jobs, "real", "2026-03-01T10:10:00Z");
        WriteRecords(factory, records.Path, "r1");
        EstimateReader reader = Reader(records.Path);
        List<(string Id, string Folder)> folders = reader.JobFolders();
        Assert.Equal(2, folders.Count);

        Directory.Move(jobs, Path.Combine(outside.Path, "jobs"));
        Directory.CreateSymbolicLink(jobs, Path.Combine(outside.Path, "jobs"));

        Assert.Single(reader.History(folders));
    }

    [UnixFact]
    public void LinkedRoot_JobsAreRead()
    {
        using TempFactoryRoot links = new();
        string linked = Path.Combine(links.Path, "root");
        Directory.CreateSymbolicLink(linked, root.Path);
        EstimateCacheTests.WriteJob(Path.Combine(root.Path, "factory", "jobs"), "real", "2026-03-01T10:10:00Z");

        EstimateReader reader = new(linked, "factory/jobs", "state.json", null, null, GithubBacklogs.None);

        Assert.NotNull(reader.RootJobs());
        Assert.Single(reader.History());
    }

    [UnixFact]
    public void LinkedFolderOfAConfiguredJobsPath_IsNotRead()
    {
        using TempFactoryRoot outside = new();
        EstimateCacheTests.WriteJob(Path.Combine(outside.Path, "work", "jobs"), "real", "2026-03-01T10:10:00Z");
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "work"), Path.Combine(outside.Path, "work"));

        EstimateReader reader = new(root.Path, "work/jobs", "state.json", null, null, GithubBacklogs.None);

        Assert.Null(reader.RootJobs());
        Assert.Empty(reader.History());
    }

    [Fact]
    public void OversizedAndNonRegularStateFiles_AreSkipped()
    {
        string jobs = Path.Combine(root.Path, "factory", "jobs");
        EstimateCacheTests.WriteJob(jobs, "big", "2026-03-01T10:10:00Z", padding: new string(' ', EstimateRules.StateFileMax));
        Directory.CreateDirectory(Path.Combine(jobs, "folder", "state.json"));
        EstimateCacheTests.WriteJob(jobs, "fine", "2026-03-01T10:10:00Z");

        Assert.Single(Reader().History());
    }

    [Fact]
    public void EstimateCode_StartsNoProcessAndWritesNothing()
    {
        string src = Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit");
        string[] forbidden =
        [
            "Process", "File.Write", "File.Create", "File.Delete", "File.Move", "File.Copy", "File.Append",
            "File.Open", "Directory.Create", "Directory.Delete", "Directory.Move", "FileMode.", "FileStream",
            "StreamWriter", "SetLastWriteTime",
        ];
        foreach (string file in new[] { "BacklogEstimate.cs", "EstimateCache.cs" })
        {
            string text = File.ReadAllText(Path.Combine(src, file));
            foreach (string name in forbidden)
            {
                Assert.False(text.Contains(name, StringComparison.Ordinal), file + " uses " + name);
            }
        }
    }

    private EstimateReader Reader(string? recordsDir = null)
    {
        return new EstimateReader(root.Path, "factory/jobs", "state.json", recordsDir, null, GithubBacklogs.None);
    }

    /// <summary>A valid <c>records.json</c> in <paramref name="factory"/> naming the folder <c>estimates</c>, and
    /// one counted job <paramref name="id"/> in that folder's <c>jobs</c> of the records clone.</summary>
    private static void WriteRecords(string factory, string clone, string id)
    {
        File.WriteAllText(
            Path.Combine(factory, "records.json"),
            "{\"remote\": \"git@example.invalid:team/records.git\", \"folder\": \"estimates\"}");
        EstimateCacheTests.WriteJob(Path.Combine(clone, "estimates", "jobs"), id, "2026-03-01T10:30:00Z");
    }

    private async Task<JsonObject> Alpha(string stateFile)
    {
        await using SampleServerFactory factory = new(root.Path, estimateStateFile: stateFile);
        return await Alpha(factory);
    }

    private static async Task<JsonObject> Alpha(SampleServerFactory factory)
    {
        HttpClient client = await factory.TokenClient();
        JsonObject response = (JsonObject)JsonNode.Parse(await client.GetStringAsync("/api/backlogs"))!;
        return (JsonObject)response["projects"]!.AsArray().Single(project => (string?)project!["name"] == Project)!;
    }
}
