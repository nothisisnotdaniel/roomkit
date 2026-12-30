using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RoomKit;

/// <summary>The <c>p25</c>, <c>median</c> and <c>p75</c> of a group's runtimes, in whole seconds.</summary>
public sealed record EstimateSpread(long P25, long Median, long P75);

/// <summary>The <c>p25</c>, <c>median</c> and <c>p75</c> of a group's token sums, and <c>Jobs</c>, how many jobs of
/// the group have tokens.</summary>
public sealed record TokenSpread(long P25, long Median, long P75, int Jobs);

/// <summary>A backlog item's runtime and token estimate from the factory's past jobs, with the rules of
/// <c>job.py estimate</c>; serialized with web defaults it has job.py's keys
/// (<c>{group, matched, jobs, waitsIncluded, runtime, tokens}</c>). <c>Group</c> is <c>project+category</c>,
/// <c>category</c>, <c>all</c> or <c>none</c> (no past job: <c>Runtime</c> and <c>Tokens</c> <c>null</c>);
/// <c>Matched</c> lists the group's features, <c>Jobs</c> its size, <c>WaitsIncluded</c> how many of them have no
/// usable <c>waited</c> (their runtime includes waits); <c>Tokens</c> is <c>null</c> when no job of the group has
/// tokens.</summary>
public sealed record BacklogEstimate(
    string Group,
    IReadOnlyList<string> Matched,
    int Jobs,
    int WaitsIncluded,
    EstimateSpread? Runtime,
    TokenSpread? Tokens)
{
    /// <summary>The group of an item without any past job.</summary>
    public const string NoneGroup = "none";

    /// <summary>job.py: NO_ESTIMATE.</summary>
    internal static readonly BacklogEstimate None = new(NoneGroup, [], 0, 0, null, null);
}

/// <summary>One past job's figures (job.py: <c>past_job</c>): its project (<c>null</c> when it is no JSON string),
/// its category, its runtime in seconds, its token sum (<c>null</c> without tokens) and whether its runtime includes
/// waits.</summary>
internal sealed record PastJob(string? Project, string? Category, long Runtime, BigInteger? Tokens, bool WaitsIncluded);

/// <summary>One open item as <c>job.py estimate</c> prints it.</summary>
internal sealed record EstimateRow(string Project, long Item, string Title, string? Category, BacklogEstimate Estimate);

/// <summary>The estimate rules of the factory's <c>job.py estimate</c> (<c>job_parts/core.py</c> <c>estimate_for</c>,
/// <c>job_parts/reports.py</c> <c>past_job</c>, <c>quantile</c>, <c>estimate_groups</c>). Each member copies the
/// job.py function or constant named in its <c>job.py:</c> comment; keep them in step (the <c>EstimateCases</c> test
/// data shows a difference).</summary>
internal static partial class EstimateRules
{
    /// job.py: MIN_JOBS
    public const int MinJobs = 5;

    /// job.py: STATE_FILE_MAX
    public const int StateFileMax = 1024 * 1024;

    /// job.py: DAILY_FILE_MAX — the largest story read for a category.
    public const int StoryFileMax = 64 * 1024;

    /// job.py: RECORDS_CONFIG_MAX
    public const int RecordsConfigMax = 4096;

    /// job.py: BACKLOG_REMOTE_MAX
    public const int RemoteMax = 300;

    /// job.py: ESTIMATE_TOKENS
    private static readonly string[] TokenKeys = ["input", "cacheRead", "output"];

    private const string CategoryPrefix = "Category:";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly UTF8Encoding ReplacingUtf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// job.py: estimate_for — the first group with <see cref="MinJobs"/> past jobs, else <c>all</c> when it has a
    /// job, else <see cref="BacklogEstimate.None"/>.
    public static BacklogEstimate For(IReadOnlyList<PastJob> history, string project, string? category)
    {
        BacklogEstimate? found = null;
        foreach ((string group, string[] matched) in Groups(category))
        {
            List<PastJob> jobs = [.. history.Where(job => Matches(job, matched, project, category))];
            if (jobs.Count >= MinJobs)
            {
                return Of(group, matched, jobs);
            }

            if (group == "all" && jobs.Count > 0)
            {
                found = Of(group, matched, jobs);
            }
        }

        return found ?? BacklogEstimate.None;
    }

    /// job.py: estimate_groups (no <c>exact</c> group: no path, mode or risk is given).
    private static IEnumerable<(string Group, string[] Matched)> Groups(string? category)
    {
        if (category is not null)
        {
            yield return ("project+category", ["project", "category"]);
            yield return ("category", ["category"]);
        }

        yield return ("all", []);
    }

    private static bool Matches(PastJob job, string[] matched, string project, string? category)
    {
        foreach (string key in matched)
        {
            bool same = key == "project"
                ? string.Equals(job.Project, project, StringComparison.Ordinal)
                : string.Equals(job.Category, category, StringComparison.Ordinal);
            if (!same)
            {
                return false;
            }
        }

        return true;
    }

    /// job.py: estimate_of
    private static BacklogEstimate Of(string group, string[] matched, List<PastJob> jobs)
    {
        List<BigInteger> tokens = [.. jobs.Where(job => job.Tokens is not null).Select(job => job.Tokens!.Value)];
        (long p25, long median, long p75) = Spread([.. jobs.Select(job => new BigInteger(job.Runtime))]);
        TokenSpread? tokenSpread = null;
        if (tokens.Count > 0)
        {
            (long t25, long tMedian, long t75) = Spread(tokens);
            tokenSpread = new TokenSpread(t25, tMedian, t75, tokens.Count);
        }

        return new BacklogEstimate(
            group, matched, jobs.Count, jobs.Count(job => job.WaitsIncluded), new EstimateSpread(p25, median, p75),
            tokenSpread);
    }

    /// job.py: spread
    private static (long P25, long Median, long P75) Spread(List<BigInteger> values)
    {
        values.Sort();
        return (Quantile(values, 0.25), Quantile(values, 0.5), Quantile(values, 0.75));
    }

    /// job.py: quantile — linear between the closest ranks of the sorted values, in double as Python's
    /// <c>int + int * float</c>, rounded half up (<c>int(x + 0.5)</c>; every value is at least 0).
    public static long Quantile(IReadOnlyList<BigInteger> ordered, double q)
    {
        double position = (ordered.Count - 1) * q;
        int low = (int)position;
        int high = Math.Min(low + 1, ordered.Count - 1);
        double value = ToDouble(ordered[low]) + (ToDouble(ordered[high] - ordered[low]) * (position - low));
        return (long)Math.Floor(value + 0.5);
    }

    /// <summary>Python's <c>float(int)</c>: exact below 2^53, else the nearest double.</summary>
    private static double ToDouble(BigInteger value)
    {
        return value >= long.MinValue && value <= long.MaxValue ? (long)value : (double)value;
    }

    /// job.py: past_job — a done, approved, non-spike job's figures, or <c>null</c> when it does not count.
    /// <paramref name="category"/> gives the category of its first story (job.py: job_category).
    public static PastJob? Past(JsonObject job, Func<JsonObject, string?> category)
    {
        if (Text(job["stage"]) != "done" || Text(job["decision"]) != "APPROVE" || Text(job["path"]) == "spike")
        {
            return null;
        }

        DateTime? start = ParseStamp(job["started"]);
        DateTime? end = ParseStamp(job["ended"]);
        if (start is null || end is null || end < start)
        {
            return null;
        }

        long seconds = (end.Value - start.Value).Ticks / TimeSpan.TicksPerSecond;
        bool known = Integer(job["waited"]) is BigInteger waited && waited >= 0;
        BigInteger runtime = known ? seconds - Integer(job["waited"])!.Value : seconds;
        return new PastJob(
            Text(job["project"]), category(job), runtime < 0 ? 0 : (long)runtime, Tokens(job), !known);
    }

    /// job.py: job_tokens — the sum of the positive integer <c>input</c>, <c>cacheRead</c> and <c>output</c> over
    /// the object values of a non-empty <c>tokens</c> object, or <c>null</c> without one.
    public static BigInteger? Tokens(JsonObject job)
    {
        if (job["tokens"] is not JsonObject agents || agents.Count == 0)
        {
            return null;
        }

        BigInteger total = 0;
        foreach (KeyValuePair<string, JsonNode?> agent in agents)
        {
            if (agent.Value is not JsonObject usage)
            {
                continue;
            }

            foreach (string key in TokenKeys)
            {
                if (Integer(usage[key]) is BigInteger value && value > 0)
                {
                    total += value;
                }
            }
        }

        return total;
    }

    /// <summary>Python's <c>isinstance(x, int) and not isinstance(x, bool)</c> for a JSON value: a number written
    /// without fraction or exponent, at full size; else <c>null</c>.</summary>
    public static BigInteger? Integer(JsonNode? value)
    {
        if (value is not JsonValue number || number.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        string raw = number.ToJsonString();
        return raw.AsSpan().IndexOfAny(".eE") < 0
            && BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger parsed)
            ? parsed
            : null;
    }

    /// <summary>A JSON string's value, else <c>null</c> (also for a string with a lone surrogate escape, which no
    /// rule can match).</summary>
    public static string? Text(JsonNode? value)
    {
        try
        {
            return WeekPlans.Text(value);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// job.py: parse_stamp — Python's <c>datetime.strptime(text, "%Y-%m-%dT%H:%M:%SZ")</c> as UTC: its regex
    /// (one-digit fields, a <c> 5</c> day, any Unicode decimal digit, <c>T</c> and <c>Z</c> in either case), then a
    /// valid date and a second below 60; else <c>null</c>.
    public static DateTime? ParseStamp(JsonNode? value)
    {
        string? text = Text(value);
        Match match = text is null ? Match.Empty : Stamp().Match(text);
        if (!match.Success)
        {
            return null;
        }

        int year = Digits(match.Groups["Y"].Value);
        int month = Digits(match.Groups["m"].Value);
        int day = Digits(match.Groups["d"].Value.TrimStart(' '));
        int second = Digits(match.Groups["S"].Value);
        if (year < 1 || day > DateTime.DaysInMonth(year, month) || second > 59)
        {
            return null;
        }

        return new DateTime(
            year, month, day, Digits(match.Groups["H"].Value), Digits(match.Groups["M"].Value), second,
            DateTimeKind.Utc);
    }

    /// <summary>Python's <c>int()</c> of decimal digits of any script.</summary>
    private static int Digits(string text)
    {
        int value = 0;
        foreach (char digit in text)
        {
            value = (value * 10) + CharUnicodeInfo.GetDecimalDigitValue(digit);
        }

        return value;
    }

    /// job.py: read_job_state's decoding — a state file's bytes as a JSON object: strict UTF-8 without BOM, a
    /// repeated key keeping its last value; else <c>null</c>. A bare <c>NaN</c> or <c>Infinity</c>, which Python
    /// reads, makes it unreadable here.
    public static JsonObject? StateObject(byte[]? data)
    {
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

    /// job.py: small_file's decoding — UTF-8 with bad bytes replaced (a BOM kept), CR and CRLF as LF.
    public static string StoryText(byte[] data)
    {
        return ReplacingUtf8.GetString(data).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    /// job.py: story_category — the value of the first line before the first <c>## </c> line that fully matches
    /// <c>Category:[ \t]*(.*)</c>, stripped as Python's <c>str.strip()</c>; an empty value, or no such line, is
    /// <c>null</c>. Lines are Python's <c>splitlines</c>; the value is not checked against the nine names.
    public static string? StoryCategory(string? text)
    {
        if (text is null)
        {
            return null;
        }

        foreach (string line in PythonLines(text))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                return null;
            }

            if (line.StartsWith(CategoryPrefix, StringComparison.Ordinal))
            {
                string value = StripPython(line[CategoryPrefix.Length..]);
                return value.Length == 0 ? null : value;
            }
        }

        return null;
    }

    /// <summary>Python's <c>str.splitlines()</c>: split on <c>\n</c>, <c>\r</c>, <c>\r\n</c>, <c>\v</c>, <c>\f</c>,
    /// U+001C–U+001E, U+0085, U+2028 and U+2029.</summary>
    public static List<string> PythonLines(string text)
    {
        List<string> lines = [];
        int start = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character is '\n' or '\r' or '\v' or '\f' or '\u001c' or '\u001d' or '\u001e' or '\u0085'
                or '\u2028' or '\u2029')
            {
                lines.Add(text[start..index]);
                if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }

                start = index + 1;
            }
        }

        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }

        return lines;
    }

    /// <summary>Python's <c>str.strip()</c>.</summary>
    public static string StripPython(string text)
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

    /// job.py: good_remote — a string of 1 to 300 code points that does not start with <c>-</c> or a remote helper
    /// (<c>&lt;transport&gt;::</c>) and has no white space or Unicode category C character.
    public static bool GoodRemote(string? value)
    {
        if (value is null || value.StartsWith('-') || RemoteHelper().IsMatch(value))
        {
            return false;
        }

        int count = 0;
        for (int index = 0; index < value.Length; index++)
        {
            if (!Rune.TryGetRuneAt(value, index, out Rune rune))
            {
                return false;
            }

            if (rune.Utf16SequenceLength == 2)
            {
                index++;
            }
            else if (WeekPlans.IsPythonSpace(value[index]))
            {
                return false;
            }

            if (ClaimWatcher.IsOther(Rune.GetUnicodeCategory(rune)))
            {
                return false;
            }

            count++;
        }

        return count is > 0 and <= RemoteMax;
    }

    /// job.py: slugify (ghbacklog) — up to six lowercase ASCII words of a title, joined by <c>-</c>, at most 50
    /// characters, else <c>item</c>.
    public static string Slug(string title)
    {
        string[] words = NotSlug().Replace(title.ToLowerInvariant(), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string joined = string.Join('-', words.Take(6));
        string slug = (joined.Length > 50 ? joined[..50] : joined).Trim('-');
        return slug.Length == 0 ? "item" : slug;
    }

    /// job.py: strptime's regex for <c>%Y-%m-%dT%H:%M:%SZ</c> (IGNORECASE; <c>\d</c> is any decimal digit).
    [GeneratedRegex(
        @"\A(?<Y>\d\d\d\d)-(?<m>1[0-2]|0[1-9]|[1-9])-(?<d>3[01]|[12]\d|0[1-9]|[1-9]| [1-9])[Tt](?<H>2[0-3]|[0-1]\d|\d):(?<M>[0-5]\d|\d):(?<S>6[0-1]|[0-5]\d|\d)[Zz]\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Stamp();

    /// job.py: REMOTE_HELPER (matched at the start)
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9+.-]*::", RegexOptions.CultureInvariant)]
    private static partial Regex RemoteHelper();

    /// job.py: RECORDS_FOLDER (full match)
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,39}\z", RegexOptions.CultureInvariant)]
    public static partial Regex RecordsFolder();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotSlug();
}

/// <summary>Reads the factory's past jobs and stories for <see cref="EstimateRules"/>, with job.py's rules
/// (<c>job_folders</c>, <c>records_jobs</c>, <c>read_job_state</c>, <c>story_file</c>, <c>story_text</c>) and without
/// following a link: every job folder (no dot name, a plain folder) of the root's jobs folder, then of the records
/// clone's (<c>FACTORY_RECORDS_DIR</c>, else <c>&lt;root&gt;-factory-records</c>; its folder from
/// <c>factory/records.json</c>), root first, an id once; stories from <c>&lt;root&gt;/&lt;project&gt;/backlog/</c>,
/// the factory's from its develop worktree when there, or for a GitHub backlog from the
/// <see cref="GithubBacklogWatcher"/>'s memory. It never writes a file or starts a process. One instance serves one
/// build: it keeps the categories it read.</summary>
internal sealed partial class EstimateReader
{
    /// <summary>The records clone's config key (job.py: the <c>FACTORY_RECORDS_DIR</c> variable).</summary>
    public const string RecordsConfigKey = "FACTORY_RECORDS_DIR";

    /// <summary>job.py: RECORDS_FILE, in the root's <c>factory/</c>.</summary>
    public const string RecordsFileName = "records.json";

    private const string Factory = "factory";

    private const string StoriesFolder = "backlog";

    private readonly string root;

    private readonly string jobsFolder;

    private readonly string stateFile;

    private readonly string[] jobsParts;

    private readonly string recordsClone;

    private readonly string developDir;

    private readonly GithubBacklogs github;

    private readonly Dictionary<(string Project, string Name), string?> categories = [];

    private readonly Dictionary<string, Dictionary<string, string?>> githubStories = new(StringComparer.Ordinal);

    /// <summary>A reader over the factory root: job states are <c>&lt;root&gt;/&lt;jobsFolder&gt;/&lt;id&gt;/&lt;stateFile&gt;</c>
    /// (<paramref name="jobsFolder"/> with <c>/</c> separators); <paramref name="recordsDir"/> and
    /// <paramref name="developDir"/> are the <c>FACTORY_RECORDS_DIR</c> and <c>FACTORY_DEVELOP_DIR</c> config values
    /// (empty or <c>null</c>: job.py's defaults).</summary>
    public EstimateReader(
        string root, string jobsFolder, string stateFile, string? recordsDir, string? developDir, GithubBacklogs github)
    {
        this.root = Path.TrimEndingDirectorySeparator(root);
        jobsParts = jobsFolder.Split('/');
        this.jobsFolder = Path.Combine([this.root, .. jobsParts]);
        this.stateFile = stateFile;
        recordsClone = string.IsNullOrEmpty(recordsDir) ? this.root + "-factory-records" : recordsDir;
        this.developDir = WeekResolver.DevelopDir(this.root, developDir);
        this.github = github;
    }

    /// <summary>The root's jobs folder.</summary>
    public string JobsFolder => jobsFolder;

    /// <summary>The root's <c>factory/records.json</c>.</summary>
    public string RecordsFile => Path.Combine(root, Factory, RecordsFileName);

    /// job.py: estimate — every <c>[ ]</c> and <c>[?]</c> numbered item of the factory and each project (ordinal
    /// name order) that has a <c>backlog.md</c> or a GitHub backlog, with its category and estimate. A file
    /// backlog that can't be read throws, as job.py fails.
    public List<EstimateRow> Estimates(IReadOnlyList<PastJob> history)
    {
        List<string> names = [Factory, .. ProjectNames()];
        List<EstimateRow> rows = [];
        foreach (string name in names)
        {
            List<(string Mark, string Text)>? items = Items(name);
            if (items is null)
            {
                continue;
            }

            foreach ((string mark, string text) in items)
            {
                if (mark is not (" " or "?") || WeekResolver.Ref(text) is not var (number, link, title))
                {
                    continue;
                }

                string? category = Category(name, link);
                rows.Add(new EstimateRow(
                    name, long.Parse(number, CultureInfo.InvariantCulture), title, category,
                    EstimateRules.For(history, name, category)));
            }
        }

        return rows;
    }

    /// <summary>The (mark, text) items of a backlog, or <c>null</c> when job.py's estimate leaves it out (no
    /// <c>backlog.md</c> file and no GitHub row). A GitHub backlog's come from memory, as job.py renders them.
    /// </summary>
    private List<(string Mark, string Text)>? Items(string name)
    {
        if (github.IsGithub(name))
        {
            GithubBacklog state = github.State(name);
            return state.IsReady
                ? [.. state.Backlog!.All.Where(entry => entry.Number is not null).OrderBy(entry => entry.Line)
                    .Select(entry => (entry.Mark, "[#" + entry.Number + "](" + StoryLink(entry) + ") " + entry.Title))]
                : [];
        }

        string file = Path.Combine(ReadDir(name), ChangeFingerprint.BacklogFileName);
        return NoFollowStat.Of(file).Kind == PathKind.File ? WeekResolver.Items(file) : null;
    }

    /// job.py: job_folders — (id, folder) of every job folder by id: the root's first, then the records clone's.
    public List<(string Id, string Folder)> JobFolders()
    {
        Dictionary<string, string> found = new(StringComparer.Ordinal);
        foreach (string? folder in new[] { RootJobs(), RecordsJobs() })
        {
            if (folder is null)
            {
                continue;
            }

            foreach (string name in Names(folder))
            {
                string path = Path.Combine(folder, name);
                if (!found.ContainsKey(name) && !name.StartsWith('.') && WeekResolver.IsUnlinked(path, PathKind.Directory))
                {
                    found[name] = path;
                }
            }
        }

        return [.. found.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (pair.Key, pair.Value))];
    }

    /// <summary>The root's jobs folder when it and every folder of its path below the root (<c>factory</c> for the
    /// default <c>factory/jobs</c>) is a folder and no link, else <c>null</c>; the root itself may be a link.</summary>
    public string? RootJobs()
    {
        return WeekResolver.IsUnlinkedBelow(root, jobsParts) ? jobsFolder : null;
    }

    /// job.py: records_jobs / records_config — the records clone's <c>&lt;folder&gt;/jobs</c> from a valid
    /// <c>records.json</c> (a regular file of at most 4 KiB, a good <c>remote</c>, a <c>folder</c> name), when
    /// neither it nor its <c>jobs</c> is a link and both are folders; else <c>null</c>.
    public string? RecordsJobs()
    {
        string? folderName = RecordsFolderName();
        return folderName is null ? null : RecordsJobs(folderName);
    }

    /// <summary>The records clone's jobs folder for a records folder name, or <c>null</c> (see
    /// <see cref="RecordsJobs()"/>).</summary>
    public string? RecordsJobs(string folderName)
    {
        string folder = Path.Combine(recordsClone, folderName);
        string jobs = Path.Combine(folder, "jobs");
        return WeekResolver.IsUnlinked(folder, PathKind.Directory) && WeekResolver.IsUnlinked(jobs, PathKind.Directory)
            ? jobs
            : null;
    }

    /// <summary>The <c>folder</c> of a valid <c>records.json</c>, or <c>null</c>.</summary>
    public string? RecordsFolderName()
    {
        string factory = Path.Combine(root, Factory);
        if (NoFollowStat.Of(RecordsFile).Kind != PathKind.File)
        {
            return null;
        }

        JsonObject? config = EstimateRules.StateObject(
            SafeFileReader.ReadBytesAt(factory, RecordsFileName, EstimateRules.RecordsConfigMax));
        if (config is null || !EstimateRules.GoodRemote(EstimateRules.Text(config["remote"])))
        {
            return null;
        }

        string? folder = EstimateRules.Text(config["folder"]);
        return folder is not null && EstimateRules.RecordsFolder().IsMatch(folder) ? folder : null;
    }

    /// job.py: job_history — the figures of every counting job, in folder-name order.
    public List<PastJob> History()
    {
        return History(JobFolders());
    }

    /// <summary>The figures of the counting jobs of <paramref name="folders"/> (from <see cref="JobFolders"/>). A
    /// job folder of the root's jobs folder is read only when <see cref="RootJobs"/> still passes right before its
    /// state is read, so a factory or jobs folder swapped for a link since the listing is skipped; records clone
    /// jobs are read as listed.</summary>
    internal List<PastJob> History(IReadOnlyList<(string Id, string Folder)> folders)
    {
        List<PastJob> history = [];
        foreach ((string _, string folder) in folders)
        {
            if (string.Equals(Path.GetDirectoryName(folder), jobsFolder, StringComparison.Ordinal) && RootJobs() is null)
            {
                continue;
            }

            JsonObject? job = EstimateRules.StateObject(
                SafeFileReader.ReadBytesAt(folder, stateFile, EstimateRules.StateFileMax));
            if (job is not null && EstimateRules.Past(job, JobCategory) is PastJob past)
            {
                history.Add(past);
            }
        }

        return history;
    }

    /// job.py: job_category — the category of a job's first story (<c>stories[0]</c> of its <c>project</c>).
    private string? JobCategory(JsonObject job)
    {
        string? project = EstimateRules.Text(job["project"]);
        string? link = job["stories"] is JsonArray stories && stories.Count > 0 ? EstimateRules.Text(stories[0]) : null;
        return project is null || link is null ? null : Category(project, link);
    }

    /// job.py: item_category / story_file / story_text — the category of the story a link names: its last part
    /// when the second-last is <c>backlog</c>, in the project's (or the factory's) backlog folder, or for a GitHub
    /// backlog the story of that file name in memory; <c>null</c> when there is none.
    public string? Category(string project, string link)
    {
        string[] parts = Separators().Split(link);
        if (parts.Length < 2 || parts[^2] != StoriesFolder || parts[^1] is "" or "." or "..")
        {
            return null;
        }

        if (project != Factory && !(WeekPlans.ProjectName().IsMatch(project) && IsProject(project)))
        {
            return null;
        }

        string name = parts[^1];
        if (categories.TryGetValue((project, name), out string? cached))
        {
            return cached;
        }

        string? category = EstimateRules.StoryCategory(StoryText(project, name));
        categories[(project, name)] = category;
        return category;
    }

    private string? StoryText(string project, string name)
    {
        if (github.IsGithub(project))
        {
            return GithubStories(project).GetValueOrDefault(name);
        }

        byte[]? data = SafeFileReader.ReadBytesAt(
            Path.Combine(ReadDir(project), StoriesFolder), name, EstimateRules.StoryFileMax);
        return data is null ? null : EstimateRules.StoryText(data);
    }

    /// job.py: ghbacklog.stories — {story file name: story} of a ready GitHub backlog in Project order (a later
    /// item of the same name wins), the names from each item's number and title as the watcher keeps them.
    private Dictionary<string, string?> GithubStories(string project)
    {
        if (githubStories.TryGetValue(project, out Dictionary<string, string?>? cached))
        {
            return cached;
        }

        Dictionary<string, string?> stories = new(StringComparer.Ordinal);
        GithubBacklog state = github.State(project);
        if (state.IsReady)
        {
            foreach (BacklogEntry entry in state.Backlog!.All.Where(entry => entry.Number is not null).OrderBy(entry => entry.Line))
            {
                stories[StoryLink(entry)[(StoriesFolder.Length + 1)..]] = state.Stories.Story(entry.Number!.Value);
            }
        }

        githubStories[project] = stories;
        return stories;
    }

    /// job.py: ghbacklog.story_path — <c>backlog/&lt;nnn&gt;-&lt;slug&gt;.md</c> of a GitHub item.
    public static string StoryLink(BacklogEntry entry)
    {
        return StoriesFolder + "/" + entry.Number!.Value.ToString("000", CultureInfo.InvariantCulture) + "-"
            + EstimateRules.Slug(entry.Title) + ".md";
    }

    /// job.py: read_dir — a project's folder, or for <c>factory</c> the develop worktree's <c>factory/</c> when it
    /// is there, else the root's.
    public string ReadDir(string project)
    {
        if (project != Factory)
        {
            return Path.Combine(root, project);
        }

        string where = Path.Combine(developDir, Factory);
        return Directory.Exists(where) ? where : Path.Combine(root, Factory);
    }

    /// job.py: is_project — not <c>factory</c>, no dot name, a folder with a <c>CLAUDE.md</c> file; unlike job.py
    /// neither may be a link.
    public bool IsProject(string name)
    {
        string folder = Path.Combine(root, name);
        return name is not (Factory or "") && !name.StartsWith('.')
            && WeekResolver.IsUnlinked(folder, PathKind.Directory)
            && WeekResolver.IsUnlinked(Path.Combine(folder, "CLAUDE.md"), PathKind.File);
    }

    /// <summary>Every project name of the root (<see cref="IsProject"/>), in ordinal order.</summary>
    public List<string> ProjectNames()
    {
        return [.. Names(root).Where(IsProject).Order(StringComparer.Ordinal)];
    }

    /// <summary>The entry names of a folder, or none when it can't be listed.</summary>
    public static List<string> Names(string folder)
    {
        try
        {
            return [.. Directory.EnumerateFileSystemEntries(folder).Select(entry => Path.GetFileName(entry))];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"[/\\]", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();
}
