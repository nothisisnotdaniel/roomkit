namespace RoomKit.Tests;

/// <summary><c>CLAUDE.md</c> and the "Feed and versioning" section of <c>docs/roomkit.md</c>, read as text, and no
/// <c>nuget.config</c> in the repo.</summary>
public sealed class RepoDocsTests
{
    private static readonly string[] TemplateTexts =
    [
        "none yet",
        "one or two sentences on what this project does",
        "The first factory job picks the stack",
        "where the source code, the tests and the entry points live",
        "naming, formatting, libraries to prefer or avoid",
    ];

    [Fact]
    public void ClaudeMd_IsFilledInAndNamesTheTestCommand()
    {
        string text = Read("CLAUDE.md");

        foreach (string template in TemplateTexts)
        {
            Assert.DoesNotContain(template, text, StringComparison.OrdinalIgnoreCase);
        }

        foreach (string heading in new[] { "What it is", "Stack", "Test command", "Layout", "Style", "Git" })
        {
            Assert.Contains("- **" + heading + ":**", text, StringComparison.Ordinal);
        }

        Assert.Contains("**Test command:** `dotnet test`", text, StringComparison.Ordinal);
        Assert.Contains("`release vX.Y.Z`", text, StringComparison.Ordinal);
        Assert.Contains("RoomKit.slnx", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_FeedSection_NamesGitHubPackagesAndTheConsumerSetup()
    {
        string docs = Read(Path.Combine("docs", "roomkit.md"));
        string section = Section(docs, "Feed and versioning");

        Assert.Contains("https://nuget.pkg.github.com/nothisisnotdaniel/index.json", section, StringComparison.Ordinal);
        Assert.Contains("read:packages", section, StringComparison.Ordinal);
        Assert.Contains("NuGetPackageSourceCredentials_github", section, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget add source", section, StringComparison.Ordinal);
        Assert.Contains("packages: read", section, StringComparison.Ordinal);
        Assert.Contains("`release vX.Y.Z`", section, StringComparison.Ordinal);
        Assert.DoesNotContain("--repo nothisisnotdaniel/controlroom", docs, StringComparison.Ordinal);
        Assert.DoesNotContain("RoomKit/feed", docs, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_FeedSection_NamesThePrereleasesTheirPruningAndTheConsumerRules()
    {
        string section = Flat(Section(Read(Path.Combine("docs", "roomkit.md")), "Feed and versioning"));

        Assert.Contains("`vX.Y.Z-develop.N`", section, StringComparison.Ordinal);
        Assert.Contains("A push that changes only `backlog.md` or files in `backlog/` makes none.", section, StringComparison.Ordinal);
        Assert.Contains("its package is also pushed to GitHub Packages", section, StringComparison.Ordinal);
        Assert.Contains(
            "prunes every `-develop` prerelease at or below it: the GitHub prereleases with their tags, and the same "
            + "package versions on GitHub Packages",
            section,
            StringComparison.Ordinal);
        Assert.Contains(
            "only by naming its version (`X.Y.Z-develop.N`) or by allowing prereleases", section, StringComparison.Ordinal);
        Assert.Contains("A pin to one stops restoring once that version is pruned", section, StringComparison.Ordinal);
        Assert.Contains("The stable update channel ignores prereleases", section, StringComparison.Ordinal);
        Assert.DoesNotContain("There are no `-develop` builds", section, StringComparison.Ordinal);
    }

    [Fact]
    public void ClaudeMd_NamesThePrereleasesAndTheirPruning()
    {
        string text = Flat(Read("CLAUDE.md"));

        Assert.Contains("`vX.Y.Z-develop.N`", text, StringComparison.Ordinal);
        Assert.Contains("also pushed to GitHub Packages", text, StringComparison.Ordinal);
        Assert.Contains("except a push that changes only `backlog.md` or `backlog/`", text, StringComparison.Ordinal);
        Assert.Contains(
            "prune the `-develop` GitHub prereleases and the package versions at or below it", text, StringComparison.Ordinal);
        Assert.Contains("The stable channel ignores prereleases.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_AppBadgeSection_NamesTheBadgeSourceAndItsSetter()
    {
        string docs = Read(Path.Combine("docs", "roomkit.md"));
        int start = docs.IndexOf("\n### App badge\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/roomkit.md has no App badge section");
        int end = docs.IndexOf("\n#", start + 1, StringComparison.Ordinal);
        string section = end < 0 ? docs[start..] : docs[start..end];

        Assert.Contains("`IPushBadgeSource`", section, StringComparison.Ordinal);
        Assert.Contains("SetPushBadge", section, StringComparison.Ordinal);
        Assert.Contains("Push badge failed; sent without a badge", section, StringComparison.Ordinal);
        Assert.Contains("Push badge timed out; sent without a badge", section, StringComparison.Ordinal);
        string flat = Flat(section);
        Assert.Contains(
            "With the factory module and no app source, the module sets its default badge after the app's hook: every push carries the blocked-job count",
            flat, StringComparison.Ordinal);
        Assert.Contains("`IJobFormat.BlockedStages`", flat, StringComparison.Ordinal);
        Assert.Contains("An app's own `SetPushBadge` wins", flat, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_SearchSection_NamesTheProjectSetter()
    {
        string docs = Read(Path.Combine("docs", "roomkit.md"));
        int start = docs.IndexOf("\n### Search\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/roomkit.md has no Search section");
        int end = docs.IndexOf("\n#", start + 1, StringComparison.Ordinal);
        string section = end < 0 ? docs[start..] : docs[start..end];

        Assert.Contains("`setRoomKitSearchProject(name)`", section, StringComparison.Ordinal);
        Assert.Contains("no project select of its own", section, StringComparison.Ordinal);
        Assert.Contains("all projects", section, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_WeekSafeReadsAndEstimates_NameTheLinkedFactoryFolder()
    {
        string docs = Read(Path.Combine("docs", "roomkit.md"));
        string week = Flat(Section(docs, "Weekly plans"));
        int safe = week.IndexOf("Safe reads:", StringComparison.Ordinal);
        Assert.True(safe >= 0, "the Weekly plans section has no Safe reads paragraph");
        string estimates = Flat(Section(docs, "Estimates"));
        int choice = estimates.IndexOf("- By choice, unlike job.py:", StringComparison.Ordinal);
        Assert.True(choice >= 0, "the Estimates section has no By choice line");
        int choiceEnd = estimates.IndexOf(" - ", choice + 1, StringComparison.Ordinal);

        Assert.Contains("a linked factory folder (`<root>/factory`)", week[safe..], StringComparison.Ordinal);
        Assert.Contains("a linked jobs folder (`<root>/factory/jobs`)", week[safe..], StringComparison.Ordinal);
        string line = choiceEnd < 0 ? estimates[choice..] : estimates[choice..choiceEnd];
        Assert.Contains("a linked factory folder (`<root>/factory`", line, StringComparison.Ordinal);
        Assert.Contains("jobs folder", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_DropAndItemWrites_NameTheUserItem()
    {
        string module = Flat(Section(Read(Path.Combine("docs", "roomkit.md")), "Factory module"));
        int drop = module.IndexOf("- The `drop` action of `/api/backlog/change`", StringComparison.Ordinal);
        Assert.True(drop >= 0, "the Factory module section has no drop paragraph");
        int dropEnd = module.IndexOf(" - `BacklogEntry.Severity`", drop, StringComparison.Ordinal);
        Assert.True(dropEnd >= 0, "the drop paragraph has no end");
        string paragraph = module[drop..dropEnd];

        Assert.Contains("removes a `[?]`, `[ ]` or `[h]` line", paragraph, StringComparison.Ordinal);
        Assert.Contains("Drop shows on `[?]`, `[ ]` and `[h]` rows", paragraph, StringComparison.Ordinal);
        Assert.Contains("next to Done in the story of a `[h]` item", paragraph, StringComparison.Ordinal);
        int writes = module.IndexOf("- Item writes (", StringComparison.Ordinal);
        Assert.True(writes >= 0, "the Factory module section has no Item writes paragraph");
        Assert.Contains(
            "`drop` on a `[ ]`, `[?]` or `[h]` row `backlog drop --project=P N`", module[writes..], StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_NameLastCheck_ItsFormatAndNullCases()
    {
        string docs = Read(Path.Combine("docs", "roomkit.md"));

        Assert.Contains("`lastCheck`", docs, StringComparison.Ordinal);
        Assert.Contains("`yyyy-MM-ddTHH:mm:ssZ`", docs, StringComparison.Ordinal);
        Assert.Contains("`last-check`", docs, StringComparison.Ordinal);
        Assert.Contains("It is `null` when the stamp is missing", docs, StringComparison.Ordinal);
    }

    [Fact]
    public void Docs_FactoryModule_DescribesTheGithubBacklogReaderAndAFakeRunner()
    {
        string docs = Read(Path.Combine("docs", "roomkit.md"));
        int start = docs.IndexOf("\n## Factory module\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/roomkit.md has no Factory module section");
        int end = docs.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        string section = end < 0 ? docs[start..] : docs[start..end];

        Assert.Contains("`GithubBacklogReader`", section, StringComparison.Ordinal);
        Assert.Contains("`IJobPyRunner`", section, StringComparison.Ordinal);
        foreach (string state in new[] { "`Loading`", "`Ready`", "`Failed`" })
        {
            Assert.Contains(state, section, StringComparison.Ordinal);
        }

        Assert.Contains("Neither runs job.py", section, StringComparison.Ordinal);
        Assert.Contains("`Story` is always `null`", section, StringComparison.Ordinal);
        Assert.Contains("Register it there and nowhere later", section, StringComparison.Ordinal);
    }

    [Fact]
    public void Repo_HoldsNoNuGetConfig()
    {
        string repo = RepoCopy.RepoFolder();
        string[] configs = [.. Directory.GetFiles(repo, "*", SearchOption.AllDirectories)
            .Where(file => !IsSkipped(repo, file))
            .Where(file => string.Equals(Path.GetFileName(file), "nuget.config", StringComparison.OrdinalIgnoreCase))];

        Assert.Empty(configs);
    }

    private static string Read(string relative)
    {
        return File.ReadAllText(Path.Combine(RepoCopy.RepoFolder(), relative)).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>The text with every run of white space (a wrapped line too) as one space.</summary>
    private static string Flat(string text)
    {
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The text after <c>## <paramref name="name"/></c> up to the next <c>## </c> heading.</summary>
    private static string Section(string docs, string name)
    {
        string header = "\n## " + name + "\n";
        int start = docs.IndexOf(header, StringComparison.Ordinal);
        Assert.True(start >= 0, "missing ## " + name);
        start += header.Length;
        int end = docs.IndexOf("\n## ", start, StringComparison.Ordinal);
        return end < 0 ? docs[start..] : docs[start..end];
    }

    private static bool IsSkipped(string root, string file)
    {
        string[] parts = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(part => part is ".git" or "bin" or "obj");
    }
}
