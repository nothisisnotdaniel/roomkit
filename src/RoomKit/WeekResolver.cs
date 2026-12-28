using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RoomKit;

/// <summary>A plan's live state (#21), worked out the way the factory's <c>job.py week</c> does it (factory #102,
/// #129): each task's status from the backlogs and the root's job states (the files <see cref="WeekJobFiles"/>
/// names), each release's tag state from two read-only git calls. Each member copies the job.py function or constant
/// named in its <c>job.py:</c> comment; keep them in step (the <c>WeekCases</c> test data shows a difference). One
/// instance serves one request: it caches the backlogs and reads the job states once. A project whose
/// <c>factory/projects.json</c> row says <c>"backlog": "github"</c> (the factory's own <c>factory</c> row too) takes
/// its items from the one <see cref="GithubBacklogs"/> snapshot the request was given (the watcher's memory; no
/// process runs), rendered as job.py's <c>ghbacklog.lines</c> renders them, and never reads its <c>backlog.md</c>. A
/// GitHub backlog that is still loading or failed counts as empty and sets <see cref="GithubNotReady"/>, so the caller
/// can tell that it was the only reason the plan can't be shown. Without a snapshot (<c>null</c>) such a project has
/// no backlog here, as before. By choice, unlike job.py: jobs only in the records clone are not read, refs and
/// prerequisites take ASCII digits only, a last tag outside <see cref="IsSafeTag"/> gives <c>missing</c>, and a
/// project folder or <c>CLAUDE.md</c> that is a link (or reparse point) is no project. A backlog that can't be read
/// throws, as job.py fails.</summary>
internal sealed partial class WeekResolver
{
    /// job.py: ACTIVE
    public static readonly IReadOnlySet<string> Active = new HashSet<string>(StringComparer.Ordinal)
    {
        "spike", "spec", "build", "review", "approve",
    };

    /// job.py: state.WAIT
    public const string Wait = "needs-human";

    /// job.py: STATE_FILE_MAX
    public const int StateFileMax = 1024 * 1024;

    /// <summary>The largest <c>factory/projects.json</c> read (job.py: STORY_CAP is larger; a real one is tiny).
    /// </summary>
    public const int ProjectsFileMax = 64 * 1024;

    /// <summary>The largest <c>backlog.md</c> read; one over it, a link or a non-regular file fails the request.
    /// </summary>
    public const int BacklogFileMax = 4 * 1024 * 1024;

    /// <summary>A project's backlog file, read inside its folder.</summary>
    private const string BacklogFileName = "backlog.md";

    /// <summary>The base branch every project's releases are counted on (job.py: BASE, via base_branch).</summary>
    public const string Base = "develop";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly string root;

    private readonly string developDir;

    private readonly WeekJobFiles jobFiles;

    private readonly WeekReads reads;

    private readonly GithubBacklogs? github;

    private readonly Dictionary<string, List<(string Mark, string Text)>?> backlogs = new(StringComparer.Ordinal);

    private JsonObject? projects;

    private bool projectsRead;

    private IReadOnlyList<JsonObject>? jobs;

    /// <summary>A resolver for one request over the factory root; <paramref name="developDir"/> is the config
    /// value of <c>FACTORY_DEVELOP_DIR</c> (empty or <c>null</c>: the default), <paramref name="jobFiles"/> where
    /// the job states are.</summary>
    public WeekResolver(string root, string? developDir, WeekJobFiles jobFiles)
        : this(root, developDir, jobFiles, WeekReads.None)
    {
    }

    /// <summary>A resolver whose every file read, folder listing and git run is preceded by
    /// <paramref name="reads"/>' check, which throws once its token is cancelled (#23). A GitHub backlog comes from
    /// <paramref name="github"/>, one snapshot per request; <c>null</c> (the default) gives a GitHub row no backlog,
    /// as before.</summary>
    public WeekResolver(
        string root, string? developDir, WeekJobFiles jobFiles, WeekReads reads, GithubBacklogs? github = null)
    {
        this.root = root;
        this.developDir = DevelopDir(root, developDir);
        this.jobFiles = jobFiles;
        this.reads = reads;
        this.github = github;
    }

    /// <summary>Why a GitHub backlog the plan reads is not ready: <c>null</c> when every one it read is ready (or
    /// there is no snapshot), <see cref="GithubBacklog.FailedReason"/> when one failed, else
    /// <see cref="GithubBacklog.LoadingReason"/>. One of the two fixed strings, never job.py or exception text. While
    /// it is set the resolved plan is not to be shown.</summary>
    public string? GithubNotReady { get; private set; }

    /// <summary>The stronger of two not-ready reasons: a failed read wins over a loading one.</summary>
    public static string StrongerReason(string? current, string next)
    {
        return current == GithubBacklog.FailedReason || next == GithubBacklog.FailedReason
            ? GithubBacklog.FailedReason
            : GithubBacklog.LoadingReason;
    }

    /// job.py: develop_dir — the config value, else <c>&lt;parent&gt;/&lt;root name&gt;-factory-develop</c>.
    public static string DevelopDir(string root, string? configured)
    {
        if (!string.IsNullOrEmpty(configured))
        {
            return configured;
        }

        string trimmed = Path.TrimEndingDirectorySeparator(root);
        return Path.Combine(Path.GetDirectoryName(trimmed) ?? trimmed, Path.GetFileName(trimmed) + "-factory-develop");
    }

    /// job.py: resolve_plan — the plan with <c>file</c>, each task's status and each release's tag state.
    public async Task<JsonObject> ResolvePlan(JsonObject plan, string path)
    {
        jobs ??= JobStates();
        JsonObject output = (JsonObject)plan.DeepClone();
        output["file"] = Path.GetFileName(path);
        JsonArray tasks = [];
        foreach (JsonNode? task in (JsonArray)plan["tasks"]!)
        {
            tasks.Add(ResolveTask((JsonObject)task!));
        }

        JsonArray releases = [];
        foreach (JsonNode? release in (JsonArray)plan["releases"]!)
        {
            releases.Add(await ResolveRelease((JsonObject)release!));
        }

        output["tasks"] = tasks;
        output["releases"] = releases;
        return output;
    }

    /// job.py: resolve_task — a copy of the task with status, waitsFor and, for a found ref, item {title, mark}.
    public JsonObject ResolveTask(JsonObject task)
    {
        JsonObject output = (JsonObject)task.DeepClone();
        string status;
        List<string> waits;
        if (task.ContainsKey("ref"))
        {
            PlanItemFound? found = PlanItem(WeekPlans.Text(task["ref"])!);
            if (found is null)
            {
                (status, waits) = ("missing", []);
            }
            else
            {
                (status, waits) = ItemStatus(found.Project, found.Listed, found.Mark, found.Text);
                output["item"] = new JsonObject { ["title"] = Title(found.Text), ["mark"] = found.Mark };
            }
        }
        else
        {
            bool done = task["done"]?.GetValueKind() == JsonValueKind.True;
            (status, waits) = (done ? "done" : "open", []);
        }

        if (status != "done" && task.ContainsKey("after") && !RefDone(WeekPlans.Text(task["after"])!))
        {
            waits.Add(WeekPlans.Text(task["after"])!);
            if (status == "open")
            {
                status = "blocked";
            }
        }

        output["status"] = status;
        output["waitsFor"] = new JsonArray([.. waits.Select(name => (JsonNode?)JsonValue.Create(name))]);
        return output;
    }

    /// job.py: resolve_release — a copy of the release with lastTag, mergesSince and status, from the read-only
    /// <c>git tag --list v* --sort=-version:refname</c> and <c>git rev-list --count --merges --first-parent</c> runs.
    public async Task<JsonObject> ResolveRelease(JsonObject release)
    {
        JsonObject output = (JsonObject)release.DeepClone();
        output["lastTag"] = null;
        output["mergesSince"] = null;
        output["status"] = "missing";
        string? project = FindProject(WeekPlans.Text(release["project"])!);
        if (project is null)
        {
            return output;
        }

        string repo = project == "factory" ? root : Path.Combine(root, project);
        if (!IsUnlinkedRepo(project, repo))
        {
            return output;
        }

        reads.Before(repo);
        string? tagOutput = await Git(repo, ["tag", "--list", "v*", "--sort=-version:refname"]);
        if (tagOutput is null)
        {
            return output;
        }

        string[] names = SplitPython(tagOutput);
        string? lastTag = names.FirstOrDefault(name => !DevelopTag().IsMatch(name));
        if ((lastTag is not null && !IsSafeTag(lastTag)) || !IsUnlinkedRepo(project, repo))
        {
            return output;
        }

        output["lastTag"] = lastTag;
        string span = lastTag is null ? "refs/heads/" + Base : "refs/tags/" + lastTag + "..refs/heads/" + Base;
        reads.Before(repo);
        string? count = (await Git(repo, ["rev-list", "--count", "--merges", "--first-parent", span]))?.Trim();
        if (count is null || count.Length == 0 || !count.All(char.IsAsciiDigit) || !int.TryParse(count, out int merges))
        {
            return output;
        }

        output["mergesSince"] = merges;
        string? version = WeekPlans.Text(release["version"]);
        if (version is not null && names.Contains("v" + version, StringComparer.Ordinal))
        {
            output["status"] = "released";
        }
        else if (release.ContainsKey("after") && !RefDone(WeekPlans.Text(release["after"])!))
        {
            output["status"] = "blocked";
        }
        else
        {
            output["status"] = merges == 0 ? "up-to-date" : "due";
        }

        return output;
    }

    /// <summary>Whether a tag may go into a git argument: <c>v</c> and at most 100 of <c>[0-9A-Za-z._+-]</c>.</summary>
    public static bool IsSafeTag(string tag)
    {
        return SafeTag().IsMatch(tag);
    }

    /// job.py: plan_item — (project, items, mark, text) of the one backlog item a plan ref names, or <c>null</c>.
    private PlanItemFound? PlanItem(string reference)
    {
        Match match = WeekPlans.PlanRefPattern().Match(reference);
        string? project = FindProject(match.Groups[1].Value);
        if (project is null)
        {
            return null;
        }

        List<(string Mark, string Text)> listed = Backlog(project) ?? [];
        string number = Number(match.Groups[2].Value);
        List<(string Mark, string Text)> found = [.. listed.Where(item => RefNumber(item.Text) == number)];
        return found.Count == 1 ? new PlanItemFound(project, listed, found[0].Mark, found[0].Text) : null;
    }

    /// job.py: ref_done — whether a plan ref names a ticked backlog item.
    private bool RefDone(string reference)
    {
        PlanItemFound? found = PlanItem(reference);
        return found is not null && found.Mark == "x";
    }

    /// job.py: item_status — (status, waitsFor) of a backlog item: done, running, waiting, missing, blocked or open.
    private (string Status, List<string> Waits) ItemStatus(
        string project, List<(string Mark, string Text)> listed, string mark, string text)
    {
        if (mark == "x")
        {
            return ("done", []);
        }

        HashSet<string?> stages = StoryStages(project, Ref(text)!.Value.Link);
        if (stages.Any(stage => stage is not null && Active.Contains(stage)))
        {
            return ("running", []);
        }

        if (mark is "h" or "?" || stages.Contains(Wait))
        {
            return ("waiting", []);
        }

        List<string> bad = [];
        List<string> open = WaitsFor(project, text, listed, bad);
        if (bad.Count > 0)
        {
            return ("missing", Qualified(project, bad));
        }

        return open.Count > 0 ? ("blocked", Qualified(project, open)) : ("open", []);
    }

    /// job.py: story_stages — the stages of the project's jobs whose <c>stories</c> list the item's story link.
    private HashSet<string?> StoryStages(string project, string link)
    {
        string[] want = StoryParts(link);
        HashSet<string?> stages = [];
        foreach (JsonObject job in jobs ??= JobStates())
        {
            if (!JsonNode.DeepEquals(job["project"], JsonValue.Create(project))
                || job["stories"] is not JsonArray stories)
            {
                continue;
            }

            if (stories.Any(story => WeekPlans.Text(story) is string path && StoryParts(path).SequenceEqual(want)))
            {
                stages.Add(job["stage"] is JsonNode stage ? StageKey(stage) : null);
            }
        }

        return stages;
    }

    /// job.py: story_parts — the last two parts of a story path, split on <c>/</c> or <c>\</c>.
    public static string[] StoryParts(string path)
    {
        string[] parts = path.Split('/', '\\');
        return parts[Math.Max(0, parts.Length - 2)..];
    }

    /// job.py: qualified — <c>#3</c> of P becomes <c>P#3</c>.
    public static List<string> Qualified(string project, List<string> names)
    {
        return [.. names.Select(name => name.StartsWith('#') ? project + name : name)];
    }

    /// job.py: waits_for (with <c>bad</c>) — the prerequisites of a line that are not merged yet; one that names no
    /// item goes into <paramref name="bad"/>.
    private List<string> WaitsFor(string project, string text, List<(string Mark, string Text)> own, List<string> bad)
    {
        List<string> output = [];
        foreach (Match after in AfterPattern().Matches(text))
        {
            foreach (string part in after.Groups[1].Value.Split(';'))
            {
                string name = StripPython(part);
                if (name.Length == 0)
                {
                    continue;
                }

                Match dep = DepPattern().Match(name);
                string? other = !dep.Success ? null
                    : dep.Groups[1].Success ? FindProject(dep.Groups[1].Value) : project;
                if (other is null)
                {
                    bad.Add(name);
                    continue;
                }

                List<(string Mark, string Text)> listed = other == project ? own : Backlog(other) ?? [];
                string number = Number(dep.Groups[2].Value);
                List<(string Mark, string Text)> found = [.. listed.Where(item => RefNumber(item.Text) == number)];
                if (found.Count != 1)
                {
                    bad.Add(name);
                    continue;
                }

                if (found[0].Mark != "x" || !Met(found[0].Text))
                {
                    output.Add(name);
                }
            }
        }

        return output;
    }

    /// job.py: met (unclaimed) — whether a ticked line is merged: the job after its <c>→</c> has no local
    /// job state file, or is done.
    private bool Met(string text)
    {
        Match match = DoneBy().Match(text);
        string? stage = match.Success ? JobStage(match.Groups[1].Value) : null;
        return stage is null || stage == "done";
    }

    /// job.py: job_stage — the stage of a job with a state file in the root's jobs folder ("unreadable" when it
    /// can't be read), or <c>null</c> without one or when a folder of the jobs path below the root is a link.
    private string? JobStage(string id)
    {
        if (!JobIdPattern().IsMatch(id))
        {
            return null;
        }

        string folder = Path.Combine(JobsFolder(), id);
        string file = Path.Combine(folder, jobFiles.StateFile);
        if (!IsUnlinkedBelow(root, jobFiles.JobsFolder.Split('/')) || !LExists(file))
        {
            return null;
        }

        JsonNode? stage = ReadJobState(folder)?["stage"];
        return stage is not null && Truthy(stage) ? StageKey(stage) : "unreadable";
    }

    /// job.py: job_states / job_folders — every readable job state of the root's jobs folder, by folder name; dot
    /// names, links and anything but a folder are skipped, and none is read when a folder of the jobs path below the
    /// root is a link (<see cref="IsUnlinkedBelow"/>).
    private List<JsonObject> JobStates()
    {
        string folder = JobsFolder();
        reads.Before(folder);
        if (!IsUnlinkedBelow(root, jobFiles.JobsFolder.Split('/')))
        {
            return [];
        }

        List<string> names;
        try
        {
            names = [.. Directory.EnumerateFileSystemEntries(folder).Select(entry => Path.GetFileName(entry))];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        names.Sort(StringComparer.Ordinal);
        List<JsonObject> states = [];
        foreach (string name in names)
        {
            DirectoryInfo info = new(Path.Combine(folder, name));
            if (name.StartsWith('.') || !info.Exists || info.LinkTarget is not null
                || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            if (ReadJobState(info.FullName) is JsonObject job)
            {
                states.Add(job);
            }
        }

        return states;
    }

    /// job.py: read_job_state — a job folder's state file as an object (strict UTF-8, at most 1 MiB, not a link),
    /// or <c>null</c>. The file is read relative to the opened folder (<see cref="SafeFileReader.ReadBytesAt(string,
    /// string, long)"/>), so a folder swapped for a link after the check in <see cref="JobStates"/> is not followed,
    /// and the folders of the jobs path below the root are checked again right before it (<see
    /// cref="IsUnlinkedBelow"/>): a factory or jobs folder swapped for a link since the listing gives <c>null</c>.
    private JsonObject? ReadJobState(string folder)
    {
        reads.Before(Path.Combine(folder, jobFiles.StateFile));
        if (!IsUnlinkedBelow(root, jobFiles.JobsFolder.Split('/')))
        {
            return null;
        }

        byte[]? data = SafeFileReader.ReadBytesAt(folder, jobFiles.StateFile, StateFileMax);
        if (data is null || data.Length == 0)
        {
            return null;
        }

        try
        {
            return WeekPlans.ParseJson(StrictUtf8.GetString(data)) as JsonObject;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The root's jobs folder: <see cref="WeekJobFiles.JobsFolder"/> under the root.</summary>
    private string JobsFolder()
    {
        return Path.Combine([root, .. jobFiles.JobsFolder.Split('/')]);
    }

    /// job.py: local_items — the (mark, text) items of a project's backlog.md from read_dir, or <c>null</c> when
    /// it has none; for a GitHub backlog (the factory's too when its <c>factory</c> row says github) the items of the
    /// request's snapshot (<see cref="GithubItems"/>), or <c>null</c> without a snapshot; cached per project as
    /// plan_item's <c>backlogs</c>. A project's (not <c>factory</c>'s) file is read relative to its folder opened
    /// without following links (<see cref="SafeFileReader.ReadBytesAt(string, string, long)"/>), so a folder swapped
    /// for a link after <see cref="IsProject"/> is not followed on Unix.
    private List<(string Mark, string Text)>? Backlog(string project)
    {
        if (backlogs.TryGetValue(project, out List<(string Mark, string Text)>? cached))
        {
            return cached;
        }

        List<(string Mark, string Text)>? listed = null;
        if (IsGithubBacklog(project))
        {
            if (github is not null)
            {
                GithubBacklog state = github.State(project);
                if (state.State == GithubReadState.Ready && state.Backlog is not null)
                {
                    listed = GithubItems(state);
                }
                else
                {
                    // job.py fails here; the plan goes on over an empty backlog so a later failure still shows.
                    string reason = state.State == GithubReadState.Failed
                        ? GithubBacklog.FailedReason
                        : GithubBacklog.LoadingReason;
                    GithubNotReady = StrongerReason(GithubNotReady, reason);
                    listed = [];
                }
            }
        }
        else
        {
            string folder = ReadDir(project);
            string file = Path.Combine(folder, BacklogFileName);
            if (LExists(file))
            {
                reads.Before(file);
                listed = project == "factory"
                    ? Items(file)
                    : Items(SafeFileReader.ReadBytesAt(folder, BacklogFileName, BacklogFileMax));
            }
        }

        backlogs[project] = listed;
        return listed;
    }

    /// job.py: items (of a GitHub snapshot) — the (mark, text) of each item as <c>ghbacklog.item_line</c> renders it:
    /// <c>[#N](backlog/NNN-slug.md) Title (after: …) → job</c>, in row order; a row without a number is skipped. A
    /// backlog that is not ready (still loading or failed) throws, as job.py fails when it can't read GitHub.
    public static List<(string Mark, string Text)> GithubItems(GithubBacklog state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.State != GithubReadState.Ready || state.Backlog is null)
        {
            throw new InvalidDataException("the GitHub backlog is not read");
        }

        List<(string Mark, string Text)> listed = [];
        foreach (BacklogEntry entry in state.Backlog.All.OrderBy(entry => entry.Line))
        {
            if (entry.Number is not int number)
            {
                continue;
            }

            StringBuilder text = new();
            text.Append("[#").Append(number.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append("](").Append(BacklogEditor.StoryPath(number, entry.Title)).Append(") ").Append(entry.Title);
            if (entry.After.Count > 0)
            {
                text.Append(" (after: ").Append(string.Join("; ", entry.After.Select(dependency =>
                    (dependency.Project ?? string.Empty) + "#"
                    + dependency.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)))).Append(')');
            }

            if (entry.Mark == "x" && DoneRest().Match(entry.Rest) is { Success: true } done)
            {
                text.Append(" → ").Append(done.Groups[1].Value);
            }

            listed.Add((entry.Mark, text.ToString()));
        }

        return listed;
    }

    /// job.py: items — the <c>ITEM</c> lines of a backlog.md, read as strict UTF-8 with universal newlines.
    /// Unlike job.py it reads only a regular file, not a link, of at most <see cref="BacklogFileMax"/> bytes,
    /// checked with <c>lstat</c> and read through <see cref="SafeFileReader"/>; anything else throws, as a
    /// non-UTF-8 backlog does.
    public static List<(string Mark, string Text)> Items(string file)
    {
        return Items(NoFollowStat.Of(file).Kind == PathKind.File
            ? SafeFileReader.ReadBytes(file, BacklogFileMax)
            : null);
    }

    /// <summary>The <c>ITEM</c> lines of a backlog.md's bytes as <see cref="Items(string)"/> reads them; <c>null</c>
    /// (a link, a non-regular file or one over the cap) throws.</summary>
    private static List<(string Mark, string Text)> Items(byte[]? data)
    {
        if (data is null)
        {
            throw new InvalidDataException("backlog.md is a link, not a regular file or too large");
        }

        string text = StrictUtf8.GetString(data)
            .Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        List<(string Mark, string Text)> listed = [];
        foreach (string line in text.Split('\n'))
        {
            Match match = ItemPattern().Match(line);
            if (match.Success)
            {
                listed.Add((match.Groups[1].Value, match.Groups[2].Value));
            }
        }

        return listed;
    }

    /// job.py: read_dir — a project's folder, or for <c>factory</c> the develop worktree's <c>factory/</c> when it
    /// is there, else the root's.
    private string ReadDir(string project)
    {
        if (project != "factory")
        {
            return Path.Combine(root, project);
        }

        string where = Path.Combine(developDir, "factory");
        return Directory.Exists(where) ? where : Path.Combine(root, "factory");
    }

    /// job.py: github_row — whether <c>factory/projects.json</c> gives the project <c>"backlog": "github"</c>. A
    /// file that is there but can't be read as a JSON object throws, as job.py fails.
    private bool IsGithubBacklog(string project)
    {
        if (!projectsRead)
        {
            projectsRead = true;
            string file = Path.Combine(root, "factory", "projects.json");
            if (LExists(file))
            {
                string? text = WeekPlans.SmallFile(file, ProjectsFileMax, reads);
                projects = (text is null ? null : WeekPlans.ParseJson(text)) as JsonObject
                    ?? throw new InvalidDataException("projects.json");
            }
        }

        return projects?[project] is JsonObject row && WeekPlans.Text(row["backlog"]) == "github";
    }

    /// job.py: find_project — <c>factory</c>, or the root folder whose name equals the name case-insensitively and
    /// that is a project (<c>is_project</c>); else <c>null</c>.
    public string? FindProject(string name)
    {
        if (name.ToLowerInvariant() == "factory")
        {
            return "factory";
        }

        reads.Before(root);
        try
        {
            return Directory.EnumerateFileSystemEntries(root).Select(entry => Path.GetFileName(entry))
                .FirstOrDefault(entry => entry.ToLowerInvariant() == name.ToLowerInvariant() && IsProject(entry));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// job.py: is_project — not <c>factory</c>, not empty, no leading dot, with a <c>CLAUDE.md</c> file. Unlike
    /// job.py neither the folder nor its <c>CLAUDE.md</c> may be a link or reparse point: both are checked without
    /// following links (<see cref="NoFollowStat"/>), so a linked folder never pulls a backlog or tags from outside
    /// the root.
    private bool IsProject(string name)
    {
        if (name is "factory" or "" || name.StartsWith('.'))
        {
            return false;
        }

        string folder = Path.Combine(root, name);
        return IsUnlinked(folder, PathKind.Directory) && IsUnlinked(Path.Combine(folder, "CLAUDE.md"), PathKind.File);
    }

    /// job.py: ref — (number, story link, title) of a numbered item line, or <c>null</c>.
    public static (string Number, string Link, string Title)? Ref(string text)
    {
        Match match = RefPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }

        string rest = StripPython(AfterPattern().Replace(Before(match.Groups[3].Value, " → "), string.Empty));
        return (Number(match.Groups[1].Value), match.Groups[2].Value, rest);
    }

    /// job.py: title — a numbered item's title, or the text before the first <c>: </c>.
    public static string Title(string text)
    {
        return Ref(text)?.Title ?? StripPython(Before(Before(text, " → "), ": "));
    }

    /// <summary>Whether a project's repo folder is still no link right before (and between) the git calls, which run
    /// in it by path; this narrows the window after <see cref="IsProject"/> (the root itself is not re-checked).
    /// </summary>
    private static bool IsUnlinkedRepo(string project, string repo)
    {
        return project == "factory" || IsUnlinked(repo, PathKind.Directory);
    }

    /// <summary>A git run's stdout when it exits 0, else <c>null</c> (a throw counts as a failure).</summary>
    private static async Task<string?> Git(string repo, IReadOnlyList<string> arguments)
    {
        try
        {
            GitResult result = await ProjectGit.Run(repo, arguments, ProjectGit.Timeout);
            return result.Ok ? result.Output : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static string? RefNumber(string text)
    {
        return Ref(text)?.Number;
    }

    /// <summary>Python's <c>int()</c> of ASCII digits, as text: without leading zeros.</summary>
    private static string Number(string digits)
    {
        string trimmed = digits.TrimStart('0');
        return trimmed.Length == 0 ? "0" : trimmed;
    }

    private static string Before(string text, string separator)
    {
        int at = text.IndexOf(separator, StringComparison.Ordinal);
        return at < 0 ? text : text[..at];
    }

    /// <summary>Python's <c>str.strip()</c>.</summary>
    private static string StripPython(string text)
    {
        int start = 0;
        int end = text.Length;
        while (start < end && WeekPlans.IsPythonSpace(text[start]))
        {
            start++;
        }

        while (end > start && WeekPlans.IsPythonSpace(text[end - 1]))
        {
            end--;
        }

        return text[start..end];
    }

    /// <summary>Python's <c>str.split()</c>.</summary>
    private static string[] SplitPython(string text)
    {
        List<string> parts = [];
        StringBuilder current = new();
        foreach (char character in text)
        {
            if (WeekPlans.IsPythonSpace(character))
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(character);
            }
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return [.. parts];
    }

    /// <summary>Python truthiness of a JSON value (<c>null</c> is handled by the caller).</summary>
    private static bool Truthy(JsonNode value)
    {
        return value switch
        {
            JsonObject obj => obj.Count > 0,
            JsonArray list => list.Count > 0,
            _ => value.GetValueKind() switch
            {
                JsonValueKind.False => false,
                JsonValueKind.String => value.GetValue<string>().Length > 0,
                JsonValueKind.Number => value.GetValue<JsonElement>().GetDouble() != 0,
                _ => true,
            },
        };
    }

    /// <summary>A stage value as the set key: its string, else its JSON text (no ACTIVE or WAIT match).</summary>
    private static string StageKey(JsonNode stage)
    {
        return WeekPlans.Text(stage) ?? "\u0000" + stage.ToJsonString();
    }

    /// <summary>Whether the path itself, links not followed, is of <paramref name="kind"/> and no reparse point (a
    /// Windows link or junction).</summary>
    internal static bool IsUnlinked(string path, PathKind kind)
    {
        if (NoFollowStat.Of(path).Kind != kind)
        {
            return false;
        }

        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether each folder of the jobs path below the root (<c>&lt;root&gt;/factory</c> and
    /// <c>&lt;root&gt;/factory/jobs</c> for the default <c>factory/jobs</c>) is a folder and no link or reparse point
    /// (<see cref="IsUnlinked"/>); the root itself may be a link.</summary>
    internal static bool IsUnlinkedBelow(string root, IEnumerable<string> parts)
    {
        string path = root;
        foreach (string part in parts)
        {
            path = Path.Combine(path, part);
            if (!IsUnlinked(path, PathKind.Directory))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary><c>os.path.lexists</c>: anything at the path, a dangling link too.</summary>
    private static bool LExists(string path)
    {
        FileInfo info = new(path);
        return info.Exists || info.LinkTarget is not null || Directory.Exists(path);
    }

    private sealed record PlanItemFound(string Project, List<(string Mark, string Text)> Listed, string Mark,
        string Text);

    /// job.py: ITEM (matched at the line start)
    [GeneratedRegex(@"\A- \[([ x?h])\] (.*)", RegexOptions.CultureInvariant)]
    private static partial Regex ItemPattern();

    /// job.py: AFTER
    [GeneratedRegex(@"\s*\(after: ([^)]*)\)", RegexOptions.CultureInvariant)]
    private static partial Regex AfterPattern();

    /// job.py: REF (matched at the start; ASCII digits)
    [GeneratedRegex(@"\A\[#([0-9]+)\]\(([^)\s]+)\)\s*(.*)", RegexOptions.CultureInvariant)]
    private static partial Regex RefPattern();

    /// job.py: DONE_BY
    [GeneratedRegex(@" → (\S+)$", RegexOptions.CultureInvariant)]
    private static partial Regex DoneBy();

    /// job.py: DEP (full match; ASCII digits)
    [GeneratedRegex(@"\A(?:([A-Za-z0-9_.-]+)#|#)([0-9]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DepPattern();

    /// job.py: DEVELOP_TAG
    [GeneratedRegex(@"-develop(?:\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DevelopTag();

    /// job.py: job_stage's id pattern
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,254}\z", RegexOptions.CultureInvariant)]
    private static partial Regex JobIdPattern();

    [GeneratedRegex(@"\Av[0-9A-Za-z._+-]{0,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeTag();

    /// <summary>The job of a done GitHub item, as RoomKit keeps it in <c>Rest</c>: <c>→ &lt;job&gt;</c>.</summary>
    [GeneratedRegex(@"\A→ (\S+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DoneRest();
}
