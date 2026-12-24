using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RoomKit;

/// <summary>One plan file name that matches <c>PLAN_NAME</c> with real dates.</summary>
internal sealed record WeekPlanName(string Name, DateOnly From, DateOnly To);

/// <summary>The check before each read on a week answer's path (#23): <see cref="Before"/> throws
/// <see cref="OperationCanceledException"/> once the token is cancelled, else tells the test seam the full path it is
/// about to read. The reads are synchronous, so a read that has started finishes and the next one throws.</summary>
internal sealed class WeekReads(CancellationToken token, Action<string>? onRead)
{
    /// <summary>No token and no seam: the reads of <see cref="WeekPlanReader.ResolveJson"/> and the plan list.</summary>
    public static readonly WeekReads None = new(CancellationToken.None, null);

    /// <summary>Throws when the token is cancelled, else reports <paramref name="path"/> to the seam.</summary>
    public void Before(string path)
    {
        token.ThrowIfCancellationRequested();
        onRead?.Invoke(path);
    }
}

/// <summary>The weekly plan files (#21), read the way the factory's <c>job.py week</c> reads them (factory #102,
/// #129): the plans folder and its names, the one plan of a week, and the plan checked field by field. Each member
/// copies the job.py function or constant named in its <c>job.py:</c> comment; keep them in step (the
/// <c>WeekCases</c> test data shows a difference). Nothing here runs a program; a broken plan gives <c>null</c>,
/// never a message.</summary>
internal static partial class WeekPlans
{
    /// <summary>The config key of the plans folder (job.py: the <c>FACTORY_PLANS_DIR</c> variable).</summary>
    public const string ConfigKey = "FACTORY_PLANS_DIR";

    /// job.py: PLAN_FILE_MAX
    public const int PlanFileMax = 1024 * 1024;

    /// job.py: WEEK_START (date.weekday() 1)
    public const DayOfWeek WeekStart = DayOfWeek.Tuesday;

    /// job.py: GOAL_STATUSES
    public static readonly IReadOnlyList<string> GoalStatuses = ["open", "reached", "dropped"];

    /// job.py: TASK_OWNERS
    public static readonly IReadOnlyList<string> TaskOwners = ["you", "collaborator", "factory"];

    /// job.py: PLAN_KEYS
    private static readonly string[] PlanKeysRequired = ["format", "week", "goals", "tasks", "releases"];

    /// job.py: PLAN_WEEK_KEYS
    private static readonly string[] WeekKeys = ["from", "to"];

    /// job.py: PLAN_GOAL_KEYS
    private static readonly string[] GoalKeys = ["title", "status", "note"];

    /// job.py: PLAN_TASK_KEYS
    private static readonly string[] TaskKeys = ["text", "owner"];

    /// job.py: PLAN_TASK_OPTIONAL
    private static readonly string[] TaskOptional = ["ref", "after", "done"];

    /// job.py: PLAN_RELEASE_KEYS
    private static readonly string[] ReleaseKeys = ["project"];

    /// job.py: PLAN_RELEASE_OPTIONAL
    private static readonly string[] ReleaseOptional = ["version", "after"];

    private static readonly UTF8Encoding ReplacingUtf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// job.py: plans_dir — the config key's folder, else <c>&lt;root&gt;/plans</c>.
    public static string PlansDir(string factoryRoot, string? configured)
    {
        return string.IsNullOrEmpty(configured) ? Path.Combine(factoryRoot, "plans") : configured;
    }

    /// job.py: plan_names — every name in the folder (files, folders and links alike, as <c>os.listdir</c>) that
    /// fully matches <c>PLAN_NAME</c> with real dates, in ordinal name order; <c>null</c> without the folder.
    public static IReadOnlyList<WeekPlanName>? PlanNames(string folder, WeekReads? reads = null)
    {
        (reads ?? WeekReads.None).Before(folder);
        List<string> names;
        try
        {
            names = [.. Directory.EnumerateFileSystemEntries(folder).Select(entry => Path.GetFileName(entry))];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }

        names.Sort(StringComparer.Ordinal);
        List<WeekPlanName> plans = [];
        foreach (string name in names)
        {
            Match match = PlanName().Match(name);
            if (match.Success && Day(match.Groups[1].Value) is DateOnly from
                && Day(match.Groups[2].Value) is DateOnly to)
            {
                plans.Add(new WeekPlanName(name, from, to));
            }
        }

        return plans;
    }

    /// job.py: current_plan — the last plan whose dates (inclusive) hold the day, or <c>null</c>.
    public static string? CurrentPlan(IReadOnlyList<WeekPlanName> plans, DateOnly day)
    {
        return plans.LastOrDefault(plan => plan.From <= day && day <= plan.To)?.Name;
    }

    /// job.py: list_plans (the <c>--list --json</c> rows) — <c>{week, from, to, file, current}</c> per plan, or
    /// <c>null</c> without the folder.
    public static JsonArray? ListPlans(string folder, DateOnly today, WeekReads? reads = null)
    {
        IReadOnlyList<WeekPlanName>? plans = PlanNames(folder, reads);
        if (plans is null)
        {
            return null;
        }

        string? current = CurrentPlan(plans, today);
        JsonArray rows = [];
        foreach (WeekPlanName plan in plans)
        {
            rows.Add(new JsonObject
            {
                ["week"] = plan.Name[..6],
                ["from"] = Iso(plan.From),
                ["to"] = Iso(plan.To),
                ["file"] = plan.Name,
                ["current"] = string.Equals(plan.Name, current, StringComparison.Ordinal),
            });
        }

        return rows;
    }

    /// job.py: week_plan — the path of the one plan whose name starts with <c>&lt;week&gt;_</c>; <c>null</c> for a
    /// malformed, missing or doubled week.
    public static string? WeekPlan(string folder, string week, WeekReads? reads = null)
    {
        if (!WeekPlanReader.IsWeek(week))
        {
            return null;
        }

        IReadOnlyList<WeekPlanName>? plans = PlanNames(folder, reads);
        List<string> names = plans is null
            ? []
            : [.. plans.Select(plan => plan.Name).Where(name => name.StartsWith(week + "_", StringComparison.Ordinal))];
        return names.Count == 1 ? Path.Combine(folder, names[0]) : null;
    }

    /// job.py: load_plan — the checked plan: a regular file (not a link) of at most 1 MiB, UTF-8 with bad bytes
    /// replaced, holding a format-1 plan for its file name; else <c>null</c>.
    public static JsonObject? LoadPlan(string path, WeekReads? reads = null)
    {
        string? text = SmallFile(path, PlanFileMax, reads);
        if (text is null || ParseJson(text) is not JsonObject plan)
        {
            return null;
        }

        return CheckPlan(plan, Path.GetFileName(path)) ? plan : null;
    }

    /// job.py: check_plan — whether the plan is a valid format-1 plan for the file name.
    public static bool CheckPlan(JsonObject plan, string name)
    {
        if (!PlanKeys(plan, PlanKeysRequired, []) || !IsFormatOne(plan["format"]) || !CheckWeek(plan, name))
        {
            return false;
        }

        return plan["goals"] is JsonArray goals && goals.All(CheckGoal)
            && plan["tasks"] is JsonArray tasks && tasks.All(CheckTask)
            && plan["releases"] is JsonArray releases && releases.All(CheckRelease);
    }

    /// job.py: check_week — the week starts on <see cref="WeekStart"/>, lasts seven days and matches the file name.
    public static bool CheckWeek(JsonObject plan, string name)
    {
        if (plan["week"] is not JsonObject week || !PlanKeys(week, WeekKeys, [])
            || PlanDay(week["from"]) is not DateOnly from || PlanDay(week["to"]) is not DateOnly to
            || from.DayOfWeek != WeekStart || to != from.AddDays(6))
        {
            return false;
        }

        Match match = PlanName().Match(name);
        return match.Success
            && string.Equals(match.Groups[1].Value, Text(week["from"]), StringComparison.Ordinal)
            && string.Equals(match.Groups[2].Value, Text(week["to"]), StringComparison.Ordinal);
    }

    /// job.py: check_goal — a title, a known status and a one-line note.
    public static bool CheckGoal(JsonNode? goal)
    {
        return goal is JsonObject value && PlanKeys(value, GoalKeys, [])
            && PlanLine(value["title"], empty: false)
            && Text(value["status"]) is string status && GoalStatuses.Contains(status, StringComparer.Ordinal)
            && PlanLine(value["note"], empty: true);
    }

    /// job.py: check_task — a text, a known owner, well-formed refs and <c>done</c> (a boolean) only without a ref.
    public static bool CheckTask(JsonNode? task)
    {
        if (task is not JsonObject value || !PlanKeys(value, TaskKeys, TaskOptional)
            || !PlanLine(value["text"], empty: false)
            || Text(value["owner"]) is not string owner || !TaskOwners.Contains(owner, StringComparer.Ordinal))
        {
            return false;
        }

        foreach (string key in new[] { "ref", "after" })
        {
            if (value.ContainsKey(key) && !PlanRef(value[key]))
            {
                return false;
            }
        }

        if (value.ContainsKey("done"))
        {
            JsonValueKind kind = value["done"]?.GetValueKind() ?? JsonValueKind.Null;
            if (kind is not (JsonValueKind.True or JsonValueKind.False) || value.ContainsKey("ref"))
            {
                return false;
            }
        }

        return true;
    }

    /// job.py: check_release — a project name, an optional <c>X.Y.Z</c> version and an optional <c>after</c> ref.
    public static bool CheckRelease(JsonNode? release)
    {
        if (release is not JsonObject value || !PlanKeys(value, ReleaseKeys, ReleaseOptional)
            || Text(value["project"]) is not string project || !ProjectName().IsMatch(project))
        {
            return false;
        }

        if (value.ContainsKey("version") && (Text(value["version"]) is not string version
            || !PlanVersion().IsMatch(version)))
        {
            return false;
        }

        return !value.ContainsKey("after") || PlanRef(value["after"]);
    }

    /// job.py: plan_keys — every required key and none outside required and optional.
    public static bool PlanKeys(JsonObject value, string[] required, string[] optional)
    {
        return required.All(value.ContainsKey)
            && value.All(pair => required.Contains(pair.Key, StringComparer.Ordinal)
                || optional.Contains(pair.Key, StringComparer.Ordinal));
    }

    /// job.py: plan_line — a one-line string without control characters (and not blank unless empty).
    public static bool PlanLine(JsonNode? value, bool empty)
    {
        if (Text(value) is not string text)
        {
            return false;
        }

        if (!empty && text.All(IsPythonSpace))
        {
            return false;
        }

        return !text.Any(character => char.GetUnicodeCategory(character) == UnicodeCategory.Control);
    }

    /// job.py: plan_ref — a <c>&lt;Project&gt;#&lt;n&gt;</c> ref (<c>PLAN_REF</c>).
    public static bool PlanRef(JsonNode? value)
    {
        return Text(value) is string text && PlanRefPattern().IsMatch(text);
    }

    /// job.py: plan_day — the date of a <c>YYYY-MM-DD</c> string, else <c>null</c>.
    public static DateOnly? PlanDay(JsonNode? value)
    {
        return Text(value) is string text && DailyDate().IsMatch(text) ? Day(text) : null;
    }

    /// job.py: small_bytes — the exact bytes of a regular file (not a link) of at most <paramref name="limit"/>
    /// bytes, else <c>null</c>. Checked with <c>lstat</c> (so a FIFO or device is never opened) and read only
    /// through <see cref="SafeFileReader"/> (no-follow, regular file, size cap on the open handle). The file sits
    /// directly in its folder, so without a link in its own name it resolves inside it. An empty file gives
    /// <c>null</c> too: every caller then fails as job.py does on empty JSON.
    public static byte[]? SmallBytes(string path, int limit, WeekReads? reads = null)
    {
        (reads ?? WeekReads.None).Before(path);
        try
        {
            if (NoFollowStat.Of(path).Kind != PathKind.File)
            {
                return null;
            }

            byte[]? data = SafeFileReader.ReadBytes(path, limit);
            return data is null || data.Length == 0 ? null : data;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// job.py: small_file — <see cref="SmallBytes"/> as text: UTF-8 with bad bytes replaced, line ends turned into
    /// <c>\n</c>.
    public static string? SmallFile(string path, int limit, WeekReads? reads = null)
    {
        byte[]? data = SmallBytes(path, limit, reads);
        return data is null
            ? null
            : ReplacingUtf8.GetString(data).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    /// <summary>JSON the way Python's <c>json.loads</c> reads it into dicts: a repeated key keeps its first place and
    /// its last value. <c>null</c> for anything that is not JSON, a leading byte order mark included.</summary>
    public static JsonNode? ParseJson(string text)
    {
        if (text.StartsWith('\ufeff'))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return ToNode(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A JSON string's value, else <c>null</c>.</summary>
    public static string? Text(JsonNode? value)
    {
        return value is JsonValue text && text.GetValueKind() == JsonValueKind.String ? text.GetValue<string>() : null;
    }

    /// <summary>Python's <c>str.isspace</c> for one UTF-16 unit: .NET's white space plus U+001C–U+001F.</summary>
    public static bool IsPythonSpace(char character)
    {
        return char.IsWhiteSpace(character) || character is >= '\u001c' and <= '\u001f';
    }

    /// <summary>Python's <c>type(x) is int and x == 1</c>: the JSON number written <c>1</c> (not <c>1.0</c>, not
    /// <c>true</c>).</summary>
    private static bool IsFormatOne(JsonNode? value)
    {
        return value is JsonValue number && number.GetValueKind() == JsonValueKind.Number
            && string.Equals(number.ToJsonString(), "1", StringComparison.Ordinal);
    }

    private static JsonNode? ToNode(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                JsonObject result = [];
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    result[property.Name] = ToNode(property.Value);
                }

                return result;
            case JsonValueKind.Array:
                JsonArray list = [];
                foreach (JsonElement item in element.EnumerateArray())
                {
                    list.Add(ToNode(item));
                }

                return list;
            case JsonValueKind.Null:
                return null;
            default:
                return JsonValue.Create(element.Clone());
        }
    }

    private static DateOnly? Day(string text)
    {
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
            out DateOnly day) ? day : null;
    }

    private static string Iso(DateOnly day)
    {
        return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// job.py: PLAN_NAME
    [GeneratedRegex(@"\A[0-9]{6}_([0-9]{4}-[0-9]{2}-[0-9]{2})-([0-9]{4}-[0-9]{2}-[0-9]{2})\.json\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex PlanName();

    /// job.py: DAILY_DATE
    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DailyDate();

    /// job.py: DAILY_PROJECT
    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z", RegexOptions.CultureInvariant)]
    public static partial Regex ProjectName();

    /// job.py: PLAN_REF
    [GeneratedRegex(@"\A([A-Za-z0-9_][A-Za-z0-9_.-]*)#([0-9]{1,6})\z", RegexOptions.CultureInvariant)]
    public static partial Regex PlanRefPattern();

    /// job.py: PLAN_VERSION
    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlanVersion();
}
