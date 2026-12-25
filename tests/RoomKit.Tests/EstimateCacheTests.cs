namespace RoomKit.Tests;

/// <summary>AC-8: the <see cref="EstimateCache"/> builds once and again only when an input's stat changes: a state
/// file, a new job folder, the records clone or a story. Each test has its own temp root and records clone.</summary>
public sealed class EstimateCacheTests : IDisposable
{
    private const string Project = "Alpha";

    private readonly TempFactoryRoot root = new();

    private readonly TempFactoryRoot records = new();

    private readonly string jobs;

    private readonly string story;

    private readonly EstimateCache cache;

    public EstimateCacheTests()
    {
        string folder = root.AddProject(Project, "- [ ] [#1](backlog/001-a.md) A\n");
        story = TempFactoryRoot.AddStory(folder, "001-a.md", "Category: feature\n");
        jobs = Path.Combine(root.Path, "factory", "jobs");
        WriteJob(jobs, "a1", "2026-03-01T10:10:00Z");
        File.WriteAllText(
            Path.Combine(root.Path, "factory", EstimateReader.RecordsFileName),
            "{\"remote\": \"git@example.invalid:team/records.git\", \"folder\": \"estimates\"}");
        Directory.CreateDirectory(Path.Combine(records.Path, "estimates", "jobs"));
        cache = new EstimateCache(root.Path, "factory/jobs", "state.json", records.Path, Path.Combine(records.Path, "none"));
    }

    [Fact]
    public void SecondRequest_DoesNotRebuild()
    {
        Estimate();
        Estimate();

        Assert.Equal(1, cache.Builds);
    }

    [Fact]
    public void StateFileRewrite_Rebuilds()
    {
        Assert.Equal(600, Estimate()!.Runtime!.Median);
        WriteJob(jobs, "a1", "2026-03-01T10:20:00Z", padding: "\n\n");

        Assert.Equal(1200, Estimate()!.Runtime!.Median);
        Assert.Equal(2, cache.Builds);
    }

    [Fact]
    public void NewJobFolder_Rebuilds()
    {
        Assert.Equal(1, Estimate()!.Jobs);
        WriteJob(jobs, "a2", "2026-03-01T10:20:00Z");

        Assert.Equal(2, Estimate()!.Jobs);
        Assert.Equal(2, cache.Builds);
    }

    [Fact]
    public void RecordsCloneJob_Rebuilds()
    {
        Estimate();
        WriteJob(Path.Combine(records.Path, "estimates", "jobs"), "r1", "2026-03-01T10:30:00Z");

        Assert.Equal(2, Estimate()!.Jobs);
        Assert.Equal(2, cache.Builds);
    }

    [Fact]
    public void StoryChange_Rebuilds()
    {
        Assert.Equal("all", Estimate()!.Group);
        File.WriteAllText(story, "Category: bugfix-and-more\n");

        Estimate();

        Assert.Equal(2, cache.Builds);
    }

    [Fact]
    public void Off_ReadsNothing()
    {
        EstimateCache off = new(root.Path, "factory/jobs", null, records.Path, null);

        Assert.False(off.IsOn);
        Assert.Null(off.For(GithubBacklogs.None)(Project, "backlog/001-a.md"));
        Assert.Equal(0, off.Builds);
    }

    public void Dispose()
    {
        root.Dispose();
        records.Dispose();
    }

    private BacklogEstimate? Estimate()
    {
        return cache.For(GithubBacklogs.None)(Project, "backlog/001-a.md");
    }

    /// <summary>A done, approved job of <see cref="Project"/> that started at 10:00 and ended at
    /// <paramref name="ended"/>, its file ending in <paramref name="padding"/>.</summary>
    internal static void WriteJob(string jobs, string id, string ended, string project = Project, string padding = "")
    {
        string folder = Path.Combine(jobs, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, "state.json"),
            "{\"project\": \"" + project + "\", \"stories\": [\"backlog/001-a.md\"], \"stage\": \"done\", "
            + "\"decision\": \"APPROVE\", \"started\": \"2026-03-01T10:00:00Z\", \"ended\": \"" + ended
            + "\", \"waited\": 0}" + padding);
    }
}
