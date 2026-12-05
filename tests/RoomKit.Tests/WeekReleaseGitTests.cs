using System.Text.Json.Nodes;

namespace RoomKit.Tests;

/// <summary>AC-7: a release line's tag state from the two read-only git calls, in temp repos with merge commits and
/// tags on <c>develop</c>.</summary>
public sealed class WeekReleaseGitTests
{
    private const string Backlog = "- [ ] [#1](backlog/001-open.md) Open item\n- [x] [#2](backlog/002-done.md) Done\n";

    [Fact]
    public async Task NoTag_CountsEveryMergeOnDevelopAndIsDue()
    {
        using TempFactoryRoot root = new();
        string repo = Repo(root);
        Merge(repo, "one");
        Merge(repo, "two");

        JsonObject release = await Resolve(root, "{\"project\":\"Times\"}");

        Assert.Null(release["lastTag"]);
        Assert.Equal(2, (int)release["mergesSince"]!);
        Assert.Equal("due", (string)release["status"]!);
    }

    [Fact]
    public async Task DevelopTagIsSkipped_MergesCountFromTheLastReleaseTag()
    {
        using TempFactoryRoot root = new();
        string repo = Repo(root);
        Merge(repo, "one");
        TempFactoryRoot.Git(repo, "tag", "v1.0.0");
        Merge(repo, "two");
        TempFactoryRoot.Git(repo, "tag", "v1.1.0-develop.3");

        JsonObject release = await Resolve(root, "{\"project\":\"times\"}");

        Assert.Equal("v1.0.0", (string)release["lastTag"]!);
        Assert.Equal(1, (int)release["mergesSince"]!);
        Assert.Equal("due", (string)release["status"]!);
        Assert.Equal("times", (string)release["project"]!);
    }

    [Fact]
    public async Task VersionTagged_IsReleased()
    {
        using TempFactoryRoot root = new();
        string repo = Repo(root);
        Merge(repo, "one");
        TempFactoryRoot.Git(repo, "tag", "v1.0.0");
        Merge(repo, "two");

        JsonObject release = await Resolve(root, "{\"project\":\"Times\",\"version\":\"1.0.0\",\"after\":\"Times#1\"}");

        Assert.Equal("released", (string)release["status"]!);
        Assert.Equal(1, (int)release["mergesSince"]!);
    }

    [Fact]
    public async Task AfterNotTicked_IsBlockedEvenWithoutMerges()
    {
        using TempFactoryRoot root = new();
        string repo = Repo(root);
        TempFactoryRoot.Git(repo, "tag", "v1.0.0");

        JsonObject blocked = await Resolve(root, "{\"project\":\"Times\",\"version\":\"1.1.0\",\"after\":\"Times#1\"}");
        JsonObject ticked = await Resolve(root, "{\"project\":\"Times\",\"after\":\"Times#2\"}");

        Assert.Equal("blocked", (string)blocked["status"]!);
        Assert.Equal(0, (int)blocked["mergesSince"]!);
        Assert.Equal("up-to-date", (string)ticked["status"]!);
    }

    [Fact]
    public async Task NoMergesSinceTheTag_IsUpToDate()
    {
        using TempFactoryRoot root = new();
        string repo = Repo(root);
        Merge(repo, "one");
        TempFactoryRoot.Git(repo, "tag", "v0.2.0");

        JsonObject release = await Resolve(root, "{\"project\":\"Times\",\"version\":\"0.3.0\"}");

        Assert.Equal("v0.2.0", (string)release["lastTag"]!);
        Assert.Equal(0, (int)release["mergesSince"]!);
        Assert.Equal("up-to-date", (string)release["status"]!);
    }

    [Fact]
    public async Task TagOutsideThePattern_IsMissingAndNeverReachesGit()
    {
        using TempFactoryRoot root = new();
        string repo = Repo(root);
        Merge(repo, "one");
        TempFactoryRoot.Git(repo, "tag", "v1.0.0;x");

        JsonObject release = await Resolve(root, "{\"project\":\"Times\"}");

        Assert.Null(release["lastTag"]);
        Assert.Null(release["mergesSince"]);
        Assert.Equal("missing", (string)release["status"]!);
        Assert.False(WeekResolver.IsSafeTag("v1.0.0;x"));
        Assert.False(WeekResolver.IsSafeTag("v" + new string('1', 101)));
        Assert.True(WeekResolver.IsSafeTag("v1.2.3-rc.1+b_2"));
    }

    [Fact]
    public async Task NoDevelopBranch_KeepsTheTagAndIsMissing()
    {
        using TempFactoryRoot root = new();
        string repo = root.AddProject("Times", Backlog);
        TempFactoryRoot.InitGit(repo, "main");
        TempFactoryRoot.Git(repo, "tag", "v1.0.0");

        JsonObject release = await Resolve(root, "{\"project\":\"Times\"}");

        Assert.Equal("v1.0.0", (string)release["lastTag"]!);
        Assert.Null(release["mergesSince"]);
        Assert.Equal("missing", (string)release["status"]!);
    }

    [Fact]
    public async Task Factory_UsesTheRootRepo()
    {
        using TempFactoryRoot root = new();
        root.AddProject("Times", Backlog);
        TempFactoryRoot.InitGit(root.Path, "develop");
        Merge(root.Path, "one");

        JsonObject release = await Resolve(root, "{\"project\":\"Factory\"}");

        Assert.Equal(1, (int)release["mergesSince"]!);
        Assert.Equal("due", (string)release["status"]!);
    }

    [Fact]
    public async Task ProjectWithoutARepo_IsMissing()
    {
        using TempFactoryRoot root = new();
        root.AddProject("Times", Backlog);

        JsonObject release = await Resolve(root, "{\"project\":\"Times\",\"version\":\"1.0.0\"}");

        Assert.Null(release["lastTag"]);
        Assert.Null(release["mergesSince"]);
        Assert.Equal("missing", (string)release["status"]!);
        Assert.Equal("1.0.0", (string)release["version"]!);
    }

    private static string Repo(TempFactoryRoot root)
    {
        string repo = root.AddProject("Times", Backlog);
        TempFactoryRoot.InitGit(repo, "develop");
        return repo;
    }

    /// <summary>A branch with one commit, merged into <c>develop</c> with a merge commit.</summary>
    private static void Merge(string repo, string name)
    {
        TempFactoryRoot.Git(repo, "checkout", "-q", "-b", name);
        File.WriteAllText(Path.Combine(repo, name + ".txt"), name);
        TempFactoryRoot.Git(repo, "add", "-A");
        TempFactoryRoot.Git(repo, "commit", "-q", "-m", name);
        TempFactoryRoot.Git(repo, "checkout", "-q", "develop");
        TempFactoryRoot.Git(repo, "merge", "-q", "--no-ff", "-m", "merge " + name, name);
    }

    private static async Task<JsonObject> Resolve(TempFactoryRoot root, string release)
    {
        WeekResolver resolver = new(root.Path, Path.Combine(root.Path, "no-develop"), WeekParityTests.FactoryJobs);
        return await resolver.ResolveRelease((JsonObject)JsonNode.Parse(release)!);
    }
}
