using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RoomKit;

/// <summary>One week that has a plan, a row of job.py's plan list (its <c>file</c> is dropped); <c>Current</c>
/// marks the last plan whose dates hold the day.</summary>
public sealed record WeekEntry(string Week, string From, string To, bool Current);

/// <summary>A plan's dates, <c>YYYY-MM-DD</c>.</summary>
public sealed record WeekDates(string From, string To);

/// <summary>A goal: <c>Status</c> is <c>open</c>, <c>reached</c> or <c>dropped</c>.</summary>
public sealed record WeekGoal(string Title, string Status, string Note);

/// <summary>The backlog item a task's ref names: its title and mark.</summary>
public sealed record WeekItem(string Title, string Mark);

/// <summary>A task with its live status; <c>Owner</c> is <c>you</c>, <c>collaborator</c> or <c>factory</c>; refs
/// are <c>&lt;Project&gt;#&lt;n&gt;</c>. <c>Ref</c>, <c>After</c> and <c>Item</c> are left out of the JSON when
/// null.</summary>
public sealed record WeekTask(
    string Text,
    string Owner,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Ref,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? After,
    string Status,
    IReadOnlyList<string> WaitsFor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WeekItem? Item);

/// <summary>A release line with its tag state. <c>Version</c> and <c>After</c> are left out of the JSON when null.
/// </summary>
public sealed record WeekRelease(
    string Project,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? After,
    string? LastTag,
    int? MergesSince,
    string Status);

/// <summary>A resolved plan, with only the documented fields.</summary>
public sealed record WeekPlan(
    WeekDates Week,
    string File,
    IReadOnlyList<WeekGoal> Goals,
    IReadOnlyList<WeekTask> Tasks,
    IReadOnlyList<WeekRelease> Releases);

/// <summary>A week answer's body: the list of weeks, the shown week and its resolved plan (both <c>null</c> when no
/// week is asked for and none is current). Serialized with <see cref="JsonSerializerDefaults.Web"/>.</summary>
public sealed record WeekResponse(IReadOnlyList<WeekEntry> Weeks, string? Week, WeekPlan? Plan);

/// <summary>Where the job states are: <c>&lt;root&gt;/&lt;JobsFolder&gt;/&lt;job id&gt;/&lt;StateFile&gt;</c>.
/// <c>JobsFolder</c> is a plain relative path with <c>/</c> separators (no empty, <c>.</c> or <c>..</c> part, no
/// <c>\</c> or <c>:</c>); <c>StateFile</c> is one file name. Anything else throws
/// <see cref="ArgumentException"/>.</summary>
public sealed record WeekJobFiles(string JobsFolder, string StateFile)
{
    /// <summary>The jobs folder, relative to the factory root, with <c>/</c> separators.</summary>
    public string JobsFolder { get; } = CheckFolder(JobsFolder);

    /// <summary>The file name of a job's state in its folder.</summary>
    public string StateFile { get; } = CheckName(StateFile, nameof(StateFile));

    private static string CheckFolder(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0 || value.StartsWith('/'))
        {
            throw new ArgumentException("The jobs folder must be a relative path.", nameof(JobsFolder));
        }

        foreach (string part in value.Split('/'))
        {
            CheckName(part, nameof(JobsFolder));
        }

        return value;
    }

    /// <summary>The value when it is one plain file or folder name, else <see cref="ArgumentException"/> naming
    /// <paramref name="name"/>.</summary>
    internal static string CheckName(string value, string name)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0 || value is "." or ".." || value.AsSpan().IndexOfAny("/\\:\0") >= 0
            || Path.IsPathRooted(value))
        {
            throw new ArgumentException("Not a plain file or folder name.", name);
        }

        return value;
    }
}

/// <summary>One week answer: the HTTP status, and either a fixed error body (<see cref="WeekPlanReader.InvalidBody"/>,
/// <see cref="WeekPlanReader.NoPlanBody"/>, <see cref="WeekPlanReader.FailedBody"/>,
/// <see cref="WeekPlanReader.LoadingBody"/> or <see cref="WeekPlanReader.GithubFailedBody"/>) or the response.
/// </summary>
public sealed record WeekAnswer(int StatusCode, string? ErrorBody, WeekResponse? Response);

/// <summary>The weekly plans of a factory root, read and resolved in process with the rules of the factory's
/// <c>job.py week</c> (nothing but two read-only git calls is run). <see cref="ListWeeks"/> lists the plans,
/// <see cref="ResolveJson"/> gives one week's resolved plan as job.py prints it, and
/// <see cref="Answer(string, DateOnly, GithubBacklogs, CancellationToken)"/> gives a host's week endpoint its whole
/// answer: without a week the current one (or <c>week</c> and <c>plan</c> <c>null</c>), a malformed week <c>400</c>
/// before anything is read, a week that is not listed <c>404</c>, and any failure the fixed <c>502</c> body; no path,
/// exception or git output is ever in it. Given a <see cref="GithubBacklogs"/> snapshot, refs into a GitHub backlog
/// resolve from it, and a plan that resolved but read a GitHub backlog that is loading or failed gives
/// <see cref="LoadingBody"/> or <see cref="GithubFailedBody"/>; without one a GitHub backlog is no backlog, as before.
/// </summary>
public sealed partial class WeekPlanReader
{
    /// <summary>The config key of the plans folder (job.py: the <c>FACTORY_PLANS_DIR</c> variable).</summary>
    public const string PlansConfigKey = WeekPlans.ConfigKey;

    /// <summary>The <c>400</c> body for a malformed week or query.</summary>
    public const string InvalidBody = "{\"error\":\"invalid\"}";

    /// <summary>The <c>404</c> body for a well-formed week that has no plan.</summary>
    public const string NoPlanBody = "{\"error\":\"no_plan\"}";

    /// <summary>The <c>502</c> body for every failure.</summary>
    public const string FailedBody = "{\"error\":\"week_failed\"}";

    /// <summary>The <c>502</c> body when the plan resolved but a GitHub backlog it reads is not read yet.</summary>
    public const string LoadingBody = "{\"error\":\"week_failed\",\"reason\":\"loading\"}";

    /// <summary>The <c>502</c> body when the plan resolved but a GitHub backlog it reads failed its last read (it wins
    /// over <see cref="LoadingBody"/>).</summary>
    public const string GithubFailedBody = "{\"error\":\"week_failed\",\"reason\":\"github_failed\"}";

    private const string WeekParameter = "week";

    private static readonly HashSet<string> GoalStatuses = new(StringComparer.Ordinal)
    {
        "open", "reached", "dropped",
    };

    private static readonly HashSet<string> Owners = new(StringComparer.Ordinal)
    {
        "you", "collaborator", "factory",
    };

    private static readonly HashSet<string> TaskStatuses = new(StringComparer.Ordinal)
    {
        "done", "running", "waiting", "blocked", "open", "missing",
    };

    private static readonly HashSet<string> ReleaseStatuses = new(StringComparer.Ordinal)
    {
        "released", "blocked", "up-to-date", "due", "missing",
    };

    private readonly string root;

    private readonly string plansFolder;

    private readonly string? developDir;

    private readonly WeekJobFiles jobs;

    /// <summary>A reader over the factory root. <paramref name="plansDir"/> and <paramref name="developDir"/> are
    /// the <c>FACTORY_PLANS_DIR</c> and <c>FACTORY_DEVELOP_DIR</c> config values (empty or <c>null</c>: job.py's
    /// default, <c>&lt;root&gt;/plans</c> and <c>&lt;parent&gt;/&lt;root name&gt;-factory-develop</c>).</summary>
    public WeekPlanReader(string factoryRoot, string? plansDir, string? developDir, WeekJobFiles jobs)
    {
        ArgumentNullException.ThrowIfNull(factoryRoot);
        ArgumentNullException.ThrowIfNull(jobs);
        root = factoryRoot;
        plansFolder = WeekPlans.PlansDir(factoryRoot, plansDir);
        this.developDir = developDir;
        this.jobs = jobs;
    }

    /// <summary>Test seam (#23): called with the full path just before each file read, folder listing and git run
    /// of <see cref="Answer(string, DateOnly, GithubBacklogs, CancellationToken)"/> and <see cref="ResolveJson"/>,
    /// after the cancellation check.</summary>
    internal Action<string>? OnRead { get; set; }

    /// <summary>The plans, in name order, with <c>current</c> on the last one whose dates hold
    /// <paramref name="today"/>; <c>null</c> when the plans folder can't be listed.</summary>
    public IReadOnlyList<WeekEntry>? ListWeeks(DateOnly today)
    {
        return ListWeeks(today, WeekReads.None);
    }

    private IReadOnlyList<WeekEntry>? ListWeeks(DateOnly today, WeekReads reads)
    {
        JsonArray? rows = WeekPlans.ListPlans(plansFolder, today, reads);
        if (rows is null)
        {
            return null;
        }

        List<WeekEntry> entries = [];
        foreach (JsonNode? row in rows)
        {
            JsonObject value = (JsonObject)row!;
            entries.Add(new WeekEntry(
                (string)value["week"]!, (string)value["from"]!, (string)value["to"]!, (bool)value["current"]!));
        }

        return entries;
    }

    /// <summary>The week's plan resolved as job.py's <c>week --json --week</c> prints it, or <c>null</c> for a
    /// malformed, missing or doubled week, a plan that breaks the rules, an unreadable backlog or any other
    /// failure.</summary>
    public async Task<JsonObject?> ResolveJson(string week)
    {
        try
        {
            return (await Resolve(week, new WeekReads(CancellationToken.None, OnRead), null))?.Plan;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>The whole answer for <paramref name="week"/> (<c>null</c>: the current week on
    /// <paramref name="today"/>). A malformed week is <c>400</c> <see cref="InvalidBody"/> before anything is read
    /// (whatever the token), a week that is not listed <c>404</c> <see cref="NoPlanBody"/>, and any failure
    /// <c>502</c> <see cref="FailedBody"/>. The token is checked before each file read, folder listing and git run;
    /// once it is cancelled the next one throws <see cref="OperationCanceledException"/>, the only exception this
    /// method throws.</summary>
    public Task<WeekAnswer> Answer(string? week, DateOnly today, CancellationToken cancellationToken = default)
    {
        return Answer(week, today, null, cancellationToken);
    }

    /// <summary><see cref="Answer(string, DateOnly, CancellationToken)"/> over one <paramref name="github"/>
    /// snapshot (a host's <c>GithubBacklogReader.Snapshot()</c>): a ref into a GitHub backlog resolves from its items,
    /// and nothing else of GitHub is read (no process runs). When the plan resolved but a GitHub backlog it reads is
    /// loading or failed, the answer is <c>502</c> <see cref="LoadingBody"/> or, when one failed,
    /// <see cref="GithubFailedBody"/>; any other failure stays <see cref="FailedBody"/>. A <c>null</c> snapshot is
    /// the answer without one.</summary>
    public async Task<WeekAnswer> Answer(
        string? week, DateOnly today, GithubBacklogs? github, CancellationToken cancellationToken = default)
    {
        if (week is not null && !IsWeek(week))
        {
            return Error(StatusCodes.Status400BadRequest, InvalidBody);
        }

        WeekReads reads = new(cancellationToken, OnRead);
        try
        {
            IReadOnlyList<WeekEntry>? weeks = ListWeeks(today, reads);
            if (weeks is null)
            {
                return Failed();
            }

            string? shown = week is null
                ? weeks.FirstOrDefault(entry => entry.Current)?.Week
                : weeks.FirstOrDefault(entry => string.Equals(entry.Week, week, StringComparison.Ordinal))?.Week;
            if (shown is null)
            {
                return week is null
                    ? new WeekAnswer(StatusCodes.Status200OK, null, new WeekResponse(weeks, null, null))
                    : Error(StatusCodes.Status404NotFound, NoPlanBody);
            }

            (JsonObject Plan, string? GithubNotReady)? resolved = await Resolve(shown, reads, github);
            WeekPlan? plan = resolved is null ? null : ReadPlan(resolved.Value.Plan.ToJsonString());
            if (plan is null)
            {
                return Failed();
            }

            // The plan resolved, so a GitHub backlog that is not ready was the only failure: its fixed reason.
            return resolved!.Value.GithubNotReady switch
            {
                null => new WeekAnswer(StatusCodes.Status200OK, null, new WeekResponse(weeks, shown, plan)),
                GithubBacklog.FailedReason => Error(StatusCodes.Status502BadGateway, GithubFailedBody),
                _ => Error(StatusCodes.Status502BadGateway, LoadingBody),
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException
            && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            return Failed();
        }
    }

    /// <summary>Whether the value is <c>YYYYWW</c> with a week 01–53.</summary>
    public static bool IsWeek(string? value)
    {
        return value is not null && WeekPattern().IsMatch(value);
    }

    /// <summary>No query (week <c>null</c>), or exactly one <c>week</c> parameter with one well-formed value; anything
    /// else is invalid (answer <c>400</c> <see cref="InvalidBody"/>).</summary>
    public static bool TryReadQuery(IQueryCollection query, out string? week)
    {
        ArgumentNullException.ThrowIfNull(query);
        week = null;
        if (query.Count == 0)
        {
            return true;
        }

        if (query.Count != 1)
        {
            return false;
        }

        KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues> only = query.First();
        if (!string.Equals(only.Key, WeekParameter, StringComparison.Ordinal) || only.Value.Count != 1
            || !IsWeek(only.Value[0]))
        {
            return false;
        }

        week = only.Value[0];
        return true;
    }

    /// <summary>The week's resolved plan over the <paramref name="github"/> snapshot (or none) with the resolver's
    /// <see cref="WeekResolver.GithubNotReady"/>, <c>null</c> for a malformed, missing or doubled week or a plan that
    /// breaks the rules; any other failure, a cancelled token's <see cref="OperationCanceledException"/> included,
    /// throws.</summary>
    internal async Task<(JsonObject Plan, string? GithubNotReady)?> Resolve(
        string week, WeekReads reads, GithubBacklogs? github)
    {
        string? path = IsWeek(week) ? WeekPlans.WeekPlan(plansFolder, week, reads) : null;
        JsonObject? loaded = path is null ? null : WeekPlans.LoadPlan(path, reads);
        if (path is null || loaded is null)
        {
            return null;
        }

        WeekResolver resolver = new(root, developDir, jobs, reads, github);
        JsonObject resolved = await resolver.ResolvePlan(loaded, path);
        return (resolved, resolver.GithubNotReady);
    }

    private static WeekAnswer Error(int status, string body)
    {
        return new WeekAnswer(status, body, null);
    }

    private static WeekAnswer Failed()
    {
        return Error(StatusCodes.Status502BadGateway, FailedBody);
    }

    /// <summary>The resolved plan as a typed plan with only the documented fields, or <c>null</c> when a field is
    /// missing, has the wrong type, or an owner, status or ref is outside job.py's documented sets.</summary>
    internal static WeekPlan? ReadPlan(string? output)
    {
        JsonElement? parsed = Parse(output);
        if (parsed is not JsonElement plan || plan.ValueKind != JsonValueKind.Object
            || !plan.TryGetProperty("week", out JsonElement dates) || dates.ValueKind != JsonValueKind.Object
            || Date(dates, "from") is not string from || Date(dates, "to") is not string to
            || Text(plan, "file") is not string file
            || ArrayOf(plan, "goals") is not JsonElement goalList
            || ArrayOf(plan, "tasks") is not JsonElement taskList
            || ArrayOf(plan, "releases") is not JsonElement releaseList)
        {
            return null;
        }

        List<WeekGoal> goals = [];
        foreach (JsonElement goal in goalList.EnumerateArray())
        {
            if (goal.ValueKind != JsonValueKind.Object || Text(goal, "title") is not string title
                || Text(goal, "status") is not string status || !GoalStatuses.Contains(status)
                || Text(goal, "note") is not string note)
            {
                return null;
            }

            goals.Add(new WeekGoal(title, status, note));
        }

        List<WeekTask> tasks = [];
        foreach (JsonElement task in taskList.EnumerateArray())
        {
            WeekTask? read = ReadTask(task);
            if (read is null)
            {
                return null;
            }

            tasks.Add(read);
        }

        List<WeekRelease> releases = [];
        foreach (JsonElement release in releaseList.EnumerateArray())
        {
            WeekRelease? read = ReadRelease(release);
            if (read is null)
            {
                return null;
            }

            releases.Add(read);
        }

        return new WeekPlan(new WeekDates(from, to), file, goals, tasks, releases);
    }

    private static WeekTask? ReadTask(JsonElement task)
    {
        if (task.ValueKind != JsonValueKind.Object || Text(task, "text") is not string text
            || Text(task, "owner") is not string owner || !Owners.Contains(owner)
            || Text(task, "status") is not string status || !TaskStatuses.Contains(status)
            || !OptionalRef(task, "ref", out string? reference) || !OptionalRef(task, "after", out string? after)
            || ArrayOf(task, "waitsFor") is not JsonElement waitList)
        {
            return null;
        }

        List<string> waitsFor = [];
        foreach (JsonElement wait in waitList.EnumerateArray())
        {
            if (wait.ValueKind != JsonValueKind.String || wait.GetString() is not string waitRef || !IsRef(waitRef))
            {
                return null;
            }

            waitsFor.Add(waitRef);
        }

        WeekItem? item = null;
        if (task.TryGetProperty("item", out JsonElement itemElement) && itemElement.ValueKind != JsonValueKind.Null)
        {
            if (itemElement.ValueKind != JsonValueKind.Object || Text(itemElement, "title") is not string itemTitle
                || Text(itemElement, "mark") is not string mark)
            {
                return null;
            }

            item = new WeekItem(itemTitle, mark);
        }

        return new WeekTask(text, owner, reference, after, status, waitsFor, item);
    }

    private static WeekRelease? ReadRelease(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object || Text(release, "project") is not string project
            || !ProjectPattern().IsMatch(project)
            || Text(release, "status") is not string status || !ReleaseStatuses.Contains(status)
            || !OptionalRef(release, "after", out string? after)
            || !release.TryGetProperty("lastTag", out JsonElement lastTagElement)
            || lastTagElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)
            || !release.TryGetProperty("mergesSince", out JsonElement mergesElement))
        {
            return null;
        }

        string? version = null;
        if (release.TryGetProperty("version", out JsonElement versionElement))
        {
            if (versionElement.ValueKind != JsonValueKind.String
                || versionElement.GetString() is not string versionText || !VersionPattern().IsMatch(versionText))
            {
                return null;
            }

            version = versionText;
        }

        int? merges = null;
        if (mergesElement.ValueKind != JsonValueKind.Null)
        {
            if (mergesElement.ValueKind != JsonValueKind.Number || !mergesElement.TryGetInt32(out int count)
                || count < 0)
            {
                return null;
            }

            merges = count;
        }

        string? lastTag = lastTagElement.ValueKind == JsonValueKind.String ? lastTagElement.GetString() : null;
        return new WeekRelease(project, version, after, lastTag, merges, status);
    }

    /// <summary>Whether the value is a <c>&lt;Project&gt;#&lt;n&gt;</c> ref (job.py's <c>PLAN_REF</c>).</summary>
    private static bool IsRef(string? value)
    {
        return value is not null && RefPattern().IsMatch(value);
    }

    private static JsonElement? Parse(string? output)
    {
        if (output is null)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(output);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement value, string name)
    {
        return value.TryGetProperty(name, out JsonElement field) && field.ValueKind == JsonValueKind.String
            ? field.GetString()
            : null;
    }

    private static string? Date(JsonElement value, string name)
    {
        string? text = Text(value, name);
        return text is not null && DatePattern().IsMatch(text) ? text : null;
    }

    private static JsonElement? ArrayOf(JsonElement value, string name)
    {
        return value.TryGetProperty(name, out JsonElement field) && field.ValueKind == JsonValueKind.Array
            ? field
            : null;
    }

    /// <summary>False when the field is there but is not a ref; a missing field is <c>null</c>.</summary>
    private static bool OptionalRef(JsonElement value, string name, out string? reference)
    {
        reference = null;
        if (!value.TryGetProperty(name, out JsonElement field))
        {
            return true;
        }

        if (field.ValueKind != JsonValueKind.String || !IsRef(field.GetString()))
        {
            return false;
        }

        reference = field.GetString();
        return true;
    }

    [GeneratedRegex(@"\A[0-9]{4}(0[1-9]|[1-4][0-9]|5[0-3])\z", RegexOptions.CultureInvariant)]
    private static partial Regex WeekPattern();

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*#[0-9]{1,6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RefPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectPattern();

    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
