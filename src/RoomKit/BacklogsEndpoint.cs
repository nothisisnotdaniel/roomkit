namespace RoomKit;

/// <summary>The factory root the server reads, fixed at start.</summary>
public sealed record FactoryRoot(string Path);

/// <summary>One project in the <c>GET /api/backlogs</c> response. <c>Version</c> is the SHA-256 of the
/// <c>backlog.md</c> bytes (<c>null</c> when unreadable), sent back with every change. <c>Next</c>, <c>Stopped</c> and
/// <c>Blocked</c> come from <see cref="BacklogPlan"/> (<c>null</c>, <c>false</c> and empty when unreadable).
/// <c>StopLine</c> is the 0-based index of the first exact stop line (<c>null</c> without one or when unreadable).
/// <c>Pending</c> is true when the backlog is read from the <see cref="BacklogWorktree"/> (<see cref="BacklogSource"/>).
/// <c>Reason</c> is set on the <c>factory</c> entry when its develop worktree can't be used
/// (<see cref="FactoryBacklog.NoWorktree"/>, <see cref="FactoryBacklog.NotDevelop"/>) and on an unreadable GitHub
/// backlog (<c>loading</c> before the first <c>job.py backlog show</c> finished, <c>github_failed</c> after a failed
/// one); left out otherwise. <c>Error</c> is the failed read's cleaned last stderr line (left out when null).
/// A GitHub backlog's <c>Version</c> is the SHA-256 of the JSON's <c>items</c> and <c>stop</c>, each entry's
/// <c>Line</c> its row index in Project order (the stop line is the row <c>StopLine</c>).
/// <c>Claims</c>, <c>ClaimsChecked</c> and <c>ClaimsStale</c> come from the <see cref="ClaimWatcher"/>'s memory.</summary>
public sealed record ProjectBacklog(
    string Name,
    bool Readable,
    IReadOnlyList<BacklogEntry> Open,
    IReadOnlyList<BacklogEntry> Approval,
    IReadOnlyList<BacklogEntry> User,
    IReadOnlyList<BacklogEntry> Done,
    string? Version,
    PlanItem? Next,
    bool Stopped,
    IReadOnlyList<BlockedItem> Blocked,
    bool Pending = false,
    int? StopLine = null,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Reason = null)
{
    /// <summary>Other machines' claims on this backlog's numbered items (<see cref="ClaimWatcher"/>), lowest item
    /// first: only items with a numbered line, never one of this factory root's own jobs.</summary>
    public IReadOnlyList<ItemClaim> Claims { get; init; } = [];

    /// <summary>A failed GitHub read's cleaned last stderr line (at most 300 characters), or <c>null</c>.</summary>
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }

    /// <summary>The UTC time of the last successful claim read, or <c>null</c>.</summary>
    public DateTimeOffset? ClaimsChecked { get; init; }

    /// <summary>True when the last claim read failed and <see cref="Claims"/> are the last known ones.</summary>
    public bool ClaimsStale { get; init; }
}

/// <summary>The <c>GET /api/backlogs</c> response.</summary>
public sealed record BacklogsResponse(IReadOnlyList<ProjectBacklog> Projects);

/// <summary><c>GET /api/backlogs</c>: every project's backlog, grouped by mark, then the factory's own
/// (<see cref="FactoryBacklog"/>) as <c>factory</c>. A GitHub backlog, the factory's too when its <c>factory</c> row
/// says github, comes from the <see cref="GithubBacklogWatcher"/>'s memory, never from its files, git or job.py.
/// Read-only, no route parameters.</summary>
public static class BacklogsEndpoint
{
    public const string Route = "/api/backlogs";

    public static void Map(WebApplication app)
    {
        app.MapMethods(Route, [HttpMethods.Get, HttpMethods.Head], async (
            FactoryRoot root, BacklogWorktree worktree, FactoryBacklog factory, ClaimWatcher claims,
            GithubBacklogWatcher github, EstimateCache estimates, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            IReadOnlyList<ProjectFolder> projects = ProjectFinder.Find(root.Path);
            GithubBacklogs githubBacklogs = github.Snapshot();
            // A factory github row makes the factory entry come from memory: its develop worktree is not looked at.
            FactorySource? factorySource = githubBacklogs.IsGithub(FactoryBacklog.Name)
                ? null
                : await BacklogSource.ForFactory(factory, worktree);
            BacklogsResponse response = Build(
                projects,
                await BacklogSource.ForAll(projects, worktree, githubBacklogs),
                factorySource,
                githubBacklogs);
            response = WithClaims(response, claims, root);
            return Results.Json(estimates.IsOn ? WithEstimates(response, estimates.For(githubBacklogs), githubBacklogs) : response);
        });
    }

    /// <summary>Adds the <see cref="BacklogEntry.Estimate"/> of every numbered open and approval entry
    /// (<c>[ ]</c> and <c>[?]</c>, as <c>job.py estimate</c>) from <paramref name="estimate"/> (project, story
    /// link); a GitHub backlog's link is the item's <c>backlog/&lt;nnn&gt;-&lt;slug&gt;.md</c>. Other entries keep
    /// <c>null</c>.</summary>
    internal static BacklogsResponse WithEstimates(
        BacklogsResponse response, Func<string, string, BacklogEstimate?> estimate, GithubBacklogs github)
    {
        List<ProjectBacklog> projects = [];
        foreach (ProjectBacklog project in response.Projects)
        {
            bool fromGithub = github.IsGithub(project.Name);
            BacklogEntry With(BacklogEntry entry)
            {
                string? link = entry.Number is null ? null : fromGithub ? EstimateReader.StoryLink(entry) : entry.Story;
                return link is null ? entry : entry with { Estimate = estimate(project.Name, link) };
            }

            projects.Add(project with { Open = [.. project.Open.Select(With)], Approval = [.. project.Approval.Select(With)] });
        }

        return new BacklogsResponse(projects);
    }

    /// <summary>Adds each project's claims from the watcher's memory (never git): only claims on an item that has a
    /// numbered line in that backlog, and none whose job is a job folder of this factory root (this machine's own
    /// job, <see cref="IJobFormat.JobFolders"/>).</summary>
    public static BacklogsResponse WithClaims(BacklogsResponse response, ClaimWatcher claims, FactoryRoot root)
    {
        HashSet<string> ownJobs = new(RoomContext.Jobs.JobFolders(root.Path).Select(folder => folder.Id), StringComparer.Ordinal);
        List<ProjectBacklog> projects = [];
        foreach (ProjectBacklog project in response.Projects)
        {
            ClaimState state = claims.State(project.Name);
            HashSet<int> numbers = [.. project.Open.Concat(project.Approval).Concat(project.User).Concat(project.Done)
                .Where(entry => entry.Number is not null)
                .Select(entry => entry.Number!.Value)];
            projects.Add(project with
            {
                Claims = [.. state.Claims
                    .Where(claim => numbers.Contains(claim.Item) && (claim.Job is null || !ownJobs.Contains(claim.Job)))
                    .OrderBy(claim => claim.Item)],
                ClaimsChecked = state.Checked,
                ClaimsStale = state.Stale,
            });
        }

        return new BacklogsResponse(projects);
    }

    /// <summary>The response for the projects, each read from its source folder (same order).</summary>
    public static BacklogsResponse Build(IReadOnlyList<ProjectFolder> projectList, IReadOnlyList<ProjectFolder> sources)
    {
        return Build(projectList, sources, null);
    }

    /// <summary>The response for the projects, each read from its source folder (same order), then, when given, the
    /// <c>factory</c> entry from its <see cref="FactorySource"/> (unreadable with its reason when it has one). Every
    /// readable backlog, the factory's too, counts for the <c>(after: …)</c> rule.</summary>
    public static BacklogsResponse Build(
        IReadOnlyList<ProjectFolder> projectList, IReadOnlyList<ProjectFolder> sources, FactorySource? factory)
    {
        return Build(projectList, sources, factory, null);
    }

    /// <summary>Like <see cref="Build(IReadOnlyList{ProjectFolder}, IReadOnlyList{ProjectFolder}, FactorySource?)"/>;
    /// a project that is a GitHub row of <paramref name="github"/> comes from its memory instead of its files: its
    /// backlog and version when ready, else unreadable with its reason and error. Its categories come from the
    /// JSON. When <c>factory</c> is a GitHub row of <paramref name="github"/>, the <c>factory</c> entry comes from its
    /// memory the same way and <paramref name="factory"/> is not used.</summary>
    internal static BacklogsResponse Build(
        IReadOnlyList<ProjectFolder> projectList,
        IReadOnlyList<ProjectFolder> sources,
        FactorySource? factory,
        GithubBacklogs? github)
    {
        github ??= GithubBacklogs.None;
        List<(ProjectFolder Project, BacklogFile? File, bool Pending, string? Reason, GithubBacklog? Github)> read = [];
        for (int index = 0; index < sources.Count; index++)
        {
            ProjectFolder source = sources[index];
            if (github.IsGithub(source.Name))
            {
                GithubBacklog state = github.State(source.Name);
                read.Add((source, github.Read(source), false, state.Reason, state));
                continue;
            }

            read.Add((source, BacklogReader.ReadFile(source), BacklogSource.IsPending(projectList[index], source), null, null));
        }

        if (github.IsGithub(FactoryBacklog.Name))
        {
            ProjectFolder factoryFolder = new(FactoryBacklog.Name, "");
            GithubBacklog state = github.State(FactoryBacklog.Name);
            read.Add((factoryFolder, github.Read(factoryFolder), false, state.Reason, state));
        }
        else if (factory is not null)
        {
            read.Add(factory.Source is null
                ? (new ProjectFolder(FactoryBacklog.Name, ""), null, false, factory.Reason, null)
                : (factory.Source, BacklogReader.ReadFile(factory.Source), factory.Pending, null, null));
        }

        BacklogWaiting waiting = BacklogWaiting.From(read.Select(item => (item.Project.Name, item.File?.Backlog)));

        List<ProjectBacklog> projects = [];
        foreach ((ProjectFolder project, BacklogFile? file, bool pending, string? reason, GithubBacklog? state) in read)
        {
            Backlog groups = file?.Backlog ?? Backlog.Empty;
            ProjectPlan plan = BacklogPlan.For(file?.Backlog, project.Name, waiting);
            bool fromJson = state is not null;
            projects.Add(new ProjectBacklog(
                project.Name,
                file is not null,
                WithWaiting(groups.Open, project, waiting, fromJson),
                WithWaiting(groups.Approval, project, waiting, fromJson),
                WithWaiting(groups.User, project, waiting, fromJson),
                WithWaiting(groups.Done, project, waiting, fromJson),
                file?.Version,
                plan.Next,
                plan.Stopped,
                plan.Blocked,
                pending,
                file?.Backlog.StopLine,
                reason)
            {
                Error = state?.Error,
            });
        }

        return new BacklogsResponse(projects);
    }

    /// <summary>Marks an entry waiting when any of its dependencies is not met (<see cref="BacklogWaiting"/>), and
    /// fills in its category and severity from its story, read once through <see cref="StoryReader"/> from the source
    /// folder (a GitHub entry, <paramref name="fromJson"/>, keeps the category and severity of its JSON).</summary>
    private static List<BacklogEntry> WithWaiting(
        IReadOnlyList<BacklogEntry> entries, ProjectFolder project, BacklogWaiting waiting, bool fromJson)
    {
        return entries
            .Select(entry =>
            {
                bool isWaiting = waiting.IsWaiting(entry, project.Name);
                if (fromJson)
                {
                    return entry with { Waiting = isWaiting };
                }

                string? story = StoryOf(project, entry);
                return entry with
                {
                    Waiting = isWaiting,
                    Category = StoryCategory.Parse(story),
                    Severity = StorySeverity.Parse(story),
                };
            })
            .ToList();
    }

    /// <summary>The category of a numbered line's story, or <c>null</c> for any other line or a story that can't be
    /// read.</summary>
    public static string? CategoryOf(ProjectFolder project, BacklogEntry entry)
    {
        return StoryCategory.Parse(StoryOf(project, entry));
    }

    /// <summary>A numbered line's story text, or <c>null</c> for any other line or a story that can't be read.</summary>
    private static string? StoryOf(ProjectFolder project, BacklogEntry entry)
    {
        return entry.Number is null || entry.Story is null ? null : StoryReader.Read(project, entry);
    }
}
