using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RoomKit;

/// <summary>Where the last <c>backlog show</c> of a GitHub project stands.</summary>
public enum GithubReadState
{
    /// <summary>No read has finished yet.</summary>
    Loading,

    /// <summary>The last read gave a backlog.</summary>
    Ready,

    /// <summary>The last read failed (non-zero exit, timeout or JSON that does not parse).</summary>
    Failed,
}

/// <summary>What RoomKit knows about one GitHub backlog: the parsed <c>Backlog</c> and its <c>Version</c> when
/// <c>Ready</c>, the cleaned and masked <c>Error</c> when <c>Failed</c>, neither while <c>Loading</c>.</summary>
/// <param name="State">Where the last read stands.</param>
/// <param name="Backlog">The backlog when ready, else <c>null</c>.</param>
/// <param name="Version">The backlog's version when ready (the one <c>/api/backlogs</c> shows), else <c>null</c>.</param>
/// <param name="Error">The cleaned, masked last stderr line of a failed read, else <c>null</c>.</param>
public sealed record GithubBacklog(GithubReadState State, Backlog? Backlog, string? Version, string? Error)
{
    /// <summary>The <c>reason</c> of an unreadable entry before the first read.</summary>
    public const string LoadingReason = "loading";

    /// <summary>The <c>reason</c> of an unreadable entry after a failed read.</summary>
    public const string FailedReason = "github_failed";

    /// <summary>The state before the first read finished.</summary>
    public static readonly GithubBacklog Loading = new(GithubReadState.Loading, null, null, null);

    /// <summary>Whether the last read gave a backlog.</summary>
    public bool IsReady => State == GithubReadState.Ready;

    /// <summary>The items' cleaned story texts from the last ready read (none otherwise).</summary>
    internal GithubStories Stories { get; init; } = GithubStories.None;

    /// <summary><c>null</c> when ready, else <see cref="LoadingReason"/> or <see cref="FailedReason"/>.</summary>
    public string? Reason => State switch
    {
        GithubReadState.Loading => LoadingReason,
        GithubReadState.Failed => FailedReason,
        _ => null,
    };

    /// <summary>The text <c>/api/changes</c> hashes: the state, the version and the error, nothing else.</summary>
    internal string Print()
    {
        return State.ToString() + "\0" + (Version ?? "-") + "\0" + (Error ?? "-");
    }
}

/// <summary>The cleaned story texts of a GitHub backlog's items, by number, and a fingerprint over all of them in
/// Project order (<c>/api/changes</c>' <c>stories</c>).</summary>
internal sealed class GithubStories
{
    /// <summary>No stories (loading, failed, or a backlog whose items have none).</summary>
    public static readonly GithubStories None = new(new Dictionary<int, string>(), []);

    /// <summary>The item with <paramref name="number"/> when it is on exactly one row of the backlog, else
    /// <c>null</c>: only such an item's story is served (<c>/api/story</c>) and linked (<c>/api/search</c>).</summary>
    public static BacklogEntry? OnlyRow(Backlog backlog, int number)
    {
        List<BacklogEntry> matches = [.. backlog.All.Where(entry => entry.Number == number)];
        return matches.Count == 1 ? matches[0] : null;
    }

    private readonly IReadOnlyDictionary<int, string> byNumber;

    private readonly ConcurrentDictionary<int, IReadOnlyList<StoryBlock>> blocks = new();

    internal GithubStories(
        IReadOnlyDictionary<int, string> byNumber, IReadOnlyList<(int Number, string? Story)> ordered)
    {
        this.byNumber = byNumber;
        StringBuilder text = new();
        foreach ((int number, string? story) in ordered)
        {
            text.Append(number.ToString(CultureInfo.InvariantCulture)).Append('\0')
                .Append(story is null ? "-" : story.Length.ToString(CultureInfo.InvariantCulture) + ":" + story)
                .Append('\n');
        }

        Print = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The lowercase SHA-256 hex over every item's number and story text, in Project order.</summary>
    public string Print { get; }

    /// <summary>The item's cleaned story, or <c>null</c> when it has none (no <c>story</c> key, or
    /// <c>null</c>).</summary>
    public string? Story(int number)
    {
        return byNumber.TryGetValue(number, out string? story) ? story : null;
    }

    /// <summary>The block tree of the item's story, parsed once per read and then kept, so repeated requests do
    /// not parse the same text again. Only call it for a number <see cref="Story"/> gives a text for.</summary>
    public IReadOnlyList<StoryBlock> Blocks(int number)
    {
        return blocks.GetOrAdd(number, key => StoryMarkdown.Parse(byNumber[key]));
    }
}

/// <summary>One request's view of the GitHub backlogs: which projects are GitHub rows (read from
/// <c>projects.json</c> once) and each one's state from the watcher's memory at that moment. A project that is no
/// GitHub row reads its <c>backlog.md</c> as before.</summary>
public sealed class GithubBacklogs
{
    /// <summary>No GitHub backlogs: every project is a file backlog.</summary>
    public static readonly GithubBacklogs None = new(new Dictionary<string, GithubBacklog>(StringComparer.Ordinal));

    private readonly IReadOnlyDictionary<string, GithubBacklog> states;

    internal GithubBacklogs(IReadOnlyDictionary<string, GithubBacklog> states)
    {
        this.states = states;
    }

    /// <summary>Whether the project is a GitHub row of <c>projects.json</c>.</summary>
    public bool IsGithub(string project)
    {
        return states.ContainsKey(project);
    }

    /// <summary>The project's state; <see cref="GithubBacklog.Loading"/> for a project that is no GitHub row.</summary>
    public GithubBacklog State(string project)
    {
        return states.TryGetValue(project, out GithubBacklog? state) ? state : GithubBacklog.Loading;
    }

    /// <summary>The project's backlog: for a GitHub project from memory (<c>null</c> unless ready; no bytes), else
    /// <see cref="BacklogReader.ReadFile"/> of <paramref name="source"/>.</summary>
    public BacklogFile? Read(ProjectFolder source)
    {
        if (!states.TryGetValue(source.Name, out GithubBacklog? state))
        {
            return BacklogReader.ReadFile(source);
        }

        return state.IsReady ? new BacklogFile(state.Backlog!, [], state.Version!) : null;
    }
}

/// <summary>Keeps the backlog of every GitHub project (a <c>projects.json</c> row with <c>"backlog": "github"</c> that
/// is also a <see cref="ProjectFinder"/> folder, and the factory's own backlog when its <c>factory</c> row says
/// github) in memory, so requests never run job.py. <see cref="StartAsync"/>
/// starts a first round without waiting for it; then a timer on the <see cref="TimeProvider"/> starts one every
/// <see cref="Interval"/> (job.py's cache age). A round runs <c>job.py backlog show --project=P --stories</c> once
/// for each project, one at a time, and skips a project whose read is still running; a round asked for while one
/// runs is skipped. <see cref="Reread"/> (after a successful write) reads one project at once, outside the schedule:
/// while a read of it runs, the ask waits for that read and then runs once, and asks that wait together share that
/// one read. A failed read replaces the last backlog with the failure and its cleaned last stderr line.</summary>
internal sealed class GithubBacklogWatcher : IHostedService, IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>Most characters of an item's title and job taken from the JSON.</summary>
    public const int MaxTitleLength = 300;

    public const int MaxJobLength = 120;

    /// <summary>Most UTF-16 characters of an item's story kept from the JSON.</summary>
    public const int MaxStoryLength = 65537;

    /// <summary>The fixed warning, logged once per process, when a GitHub row names a folder that starts with
    /// <c>-</c>. It names no folder.</summary>
    internal const string DashWarning =
        "A GitHub backlog row names a project folder that starts with '-'; it is read as a file backlog";

    private static readonly HashSet<string> Marks = new(StringComparer.Ordinal) { " ", "?", "h", "x" };

    /// <summary>Lets <see cref="DashWarning"/> be logged only once in the process.</summary>
    internal static readonly OnceGate DashGate = new();

    private readonly FactoryRoot root;

    private readonly IJobPyRunner runner;

    private readonly TimeProvider time;

    private readonly ILogger<GithubBacklogWatcher> logger;

    private readonly ConcurrentDictionary<string, Slot> slots = new(StringComparer.Ordinal);

    private readonly CancellationTokenSource stopping = new();

    private readonly SemaphoreSlim rounds = new(1, 1);

    private ITimer? timer;

    private int disposed;

    public GithubBacklogWatcher(
        FactoryRoot root, IJobPyRunner runner, TimeProvider time, ILogger<GithubBacklogWatcher> logger)
    {
        this.root = root;
        this.runner = runner;
        this.time = time;
        this.logger = logger;
    }

    /// <summary>The first round, started by <see cref="StartAsync"/>.</summary>
    internal Task FirstRound { get; private set; } = Task.CompletedTask;

    /// <summary>The round the timer started last (a finished task before the first tick).</summary>
    internal Task LastRound { get; private set; } = Task.CompletedTask;

    /// <summary>The GitHub rows of <c>projects.json</c> with each one's state, read now.</summary>
    public GithubBacklogs Snapshot()
    {
        Dictionary<string, GithubBacklog> states = new(StringComparer.Ordinal);
        foreach (string name in Rows())
        {
            states[name] = State(name);
        }

        return new GithubBacklogs(states);
    }

    /// <summary>The GitHub rows of <c>projects.json</c> without any name that starts with <c>-</c> (see
    /// <see cref="GithubRows"/>), with the process-wide <see cref="DashGate"/>.</summary>
    private List<string> Rows()
    {
        return GithubRows(root.Path, DashGate, logger);
    }

    /// <summary>The GitHub rows of <c>projects.json</c> under <paramref name="rootPath"/> without any name that
    /// starts with <c>-</c>: such a folder stays a file backlog and its name never reaches job.py, where it could
    /// read as an option. The first drop that gets through <paramref name="gate"/> logs
    /// <see cref="DashWarning"/>.</summary>
    internal static List<string> GithubRows(string rootPath, OnceGate gate, ILogger logger)
    {
        List<string> names = [];
        bool dropped = false;
        foreach (string name in GithubBacklogRows.Read(rootPath))
        {
            if (name.StartsWith('-'))
            {
                dropped = true;
            }
            else
            {
                names.Add(name);
            }
        }

        if (dropped && gate.TryEnter())
        {
            logger.LogWarning(DashWarning);
        }

        return names;
    }

    /// <summary>The project's last read, or <see cref="GithubBacklog.Loading"/> before one finished.</summary>
    public GithubBacklog State(string project)
    {
        return slots.TryGetValue(project, out Slot? slot) ? slot.State : GithubBacklog.Loading;
    }

    /// <summary>How many re-reads of the project wait for its running read (a test seam).</summary>
    internal int WaitingAsks(string project)
    {
        return slots.TryGetValue(project, out Slot? slot) ? Volatile.Read(ref slot.Asks) : 0;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        FirstRound = Task.Run(Round, CancellationToken.None);
        timer = time.CreateTimer(_ => LastRound = Round(), null, Interval, Interval);
        return Task.CompletedTask;
    }

    /// <summary>Stops the timer, cancels every running job.py and waits for the first round.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        await stopping.CancelAsync();
        try
        {
            await FirstRound.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The host gave up waiting.
        }
    }

    /// <summary>Stops the timer and cancels every running job.py. The container may call it twice (the singleton and
    /// the hosted service are one object); the token source is left to the collector, as a read may still hold its
    /// token.</summary>
    public void Dispose()
    {
        timer?.Dispose();
        if (Interlocked.Exchange(ref disposed, 1) == 0)
        {
            stopping.Cancel();
        }
    }

    /// <summary>Reads the project now (after a successful write) and completes once a read that started after this
    /// call has finished. Never throws.</summary>
    public Task Reread(string project)
    {
        return Read(project, queue: true);
    }

    /// <summary>Runs a write (a <c>backlog</c> edit, <c>unstop</c>, <c>add</c> or <c>category</c>) with
    /// <see cref="JobPy.WriteTimeout"/>, with <paramref name="input"/> as its standard input when it is not
    /// <c>null</c> (<c>backlog story</c>).</summary>
    public Task<JobPyResult> Write(IReadOnlyList<string> arguments, string? input = null)
    {
        return JobPy.Run(runner, time, arguments, input, JobPy.WriteTimeout, stopping.Token);
    }

    /// <summary>One round: every GitHub project in name order, one at a time, the <c>factory</c> row among them
    /// (it is no <see cref="ProjectFinder"/> folder). A round asked for while one runs is skipped. Never
    /// throws.</summary>
    internal async Task Round()
    {
        if (!await rounds.WaitAsync(0))
        {
            return;
        }

        try
        {
            List<string> names;
            try
            {
                HashSet<string> folders = new(
                    ProjectFinder.Find(root.Path).Select(project => project.Name), StringComparer.Ordinal);
                names = [.. Rows()
                    .Where(name => folders.Contains(name) || string.Equals(name, FactoryBacklog.Name, StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal)];
            }
            catch (Exception)
            {
                logger.LogWarning("GitHub backlog round could not list the projects");
                return;
            }

            foreach (string name in names)
            {
                if (stopping.IsCancellationRequested)
                {
                    return;
                }

                await Read(name, queue: false);
            }
        }
        finally
        {
            rounds.Release();
        }
    }

    /// <summary>Starts a read of the project, or, while one runs, returns that read (<paramref name="queue"/> false)
    /// or the one queued after it (<paramref name="queue"/> true; asks that wait together share it).</summary>
    private Task Read(string project, bool queue)
    {
        Slot slot = slots.GetOrAdd(project, _ => new Slot());
        TaskCompletionSource? start = null;
        Task result;
        lock (slot.Gate)
        {
            if (slot.Running is null)
            {
                start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                slot.Running = start;
                result = start.Task;
            }
            else if (!queue)
            {
                return slot.Running.Task;
            }
            else
            {
                slot.Queued ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                slot.Asks += 1;
                result = slot.Queued.Task;
            }
        }

        if (start is not null)
        {
            _ = Drive(slot, project, start);
        }

        return result;
    }

    /// <summary>Runs the read, then the queued one if any, until nothing waits.</summary>
    private async Task Drive(Slot slot, string project, TaskCompletionSource current)
    {
        while (true)
        {
            try
            {
                slot.State = await ReadOnce(project);
            }
            catch (Exception)
            {
                logger.LogWarning("GitHub backlog read failed");
                slot.State = new GithubBacklog(GithubReadState.Failed, null, null, "the backlog read failed");
            }

            TaskCompletionSource? next;
            lock (slot.Gate)
            {
                next = slot.Queued;
                slot.Queued = null;
                slot.Asks = 0;
                slot.Running = next;
            }

            current.TrySetResult();
            if (next is null)
            {
                return;
            }

            current = next;
        }
    }

    private async Task<GithubBacklog> ReadOnce(string project)
    {
        JobPyResult result = await JobPy.Run(
            runner, time, ["backlog", "show", "--project=" + project, "--stories"], JobPy.ShowTimeout, stopping.Token);
        string error = JobPy.LastLine(result.Stderr);
        if (result.TimedOut)
        {
            return Failed(error, "job.py backlog show did not finish in time");
        }

        if (result.ExitCode != 0)
        {
            return Failed(
                error, "job.py backlog show exited with code " + result.ExitCode.ToString(CultureInfo.InvariantCulture));
        }

        return ParseWithStories(result.Stdout) is (Backlog backlog, string version, GithubStories stories)
            ? new GithubBacklog(GithubReadState.Ready, backlog, version, null) { Stories = stories }
            : Failed(error, "job.py backlog show printed no valid backlog JSON");
    }

    private static GithubBacklog Failed(string error, string fallback)
    {
        return new GithubBacklog(GithubReadState.Failed, null, null, error.Length > 0 ? error : fallback);
    }

    /// <summary>The backlog and version from <c>backlog show</c> JSON, or <c>null</c> when it does not parse. Items
    /// keep Project order; an item's <c>Line</c> is its row index, where the stop line is the row at index
    /// <c>stop</c>. The version is the SHA-256 of the compact JSON of <c>items</c> and <c>stop</c> only (never
    /// <c>fetched</c>) and without each item's <c>story</c>. Titles and jobs lose their Unicode category C characters
    /// and are capped; a category that is not a known name is dropped.</summary>
    public static (Backlog Backlog, string Version)? Parse(string json)
    {
        return ParseWithStories(json) is (Backlog backlog, string version, _) ? (backlog, version) : null;
    }

    /// <summary><see cref="Parse"/> plus the items' stories: each <c>story</c> loses its Unicode category C
    /// characters except <c>\n</c> and tab and is capped at <see cref="MaxStoryLength"/>; a <c>story</c> that is
    /// neither a string nor <c>null</c> makes the JSON invalid.</summary>
    internal static (Backlog Backlog, string Version, GithubStories Stories)? ParseWithStories(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement rootElement = document.RootElement;
            if (rootElement.ValueKind != JsonValueKind.Object
                || !rootElement.TryGetProperty("items", out JsonElement items)
                || items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            int count = items.GetArrayLength();
            int? stop = null;
            if (rootElement.TryGetProperty("stop", out JsonElement stopElement) && stopElement.ValueKind != JsonValueKind.Null)
            {
                if (stopElement.ValueKind != JsonValueKind.Number || !stopElement.TryGetInt32(out int stopIndex)
                    || stopIndex < 0 || stopIndex > count)
                {
                    return null;
                }

                stop = stopIndex;
            }

            List<BacklogEntry> open = [];
            List<BacklogEntry> approval = [];
            List<BacklogEntry> user = [];
            List<BacklogEntry> done = [];
            Dictionary<int, string> stories = [];
            List<(int Number, string? Story)> ordered = [];
            int index = 0;
            foreach (JsonElement item in items.EnumerateArray())
            {
                BacklogEntry? entry = Entry(item);
                if (entry is null || !Optional(item, "story", out string? rawStory))
                {
                    return null;
                }

                string? story = rawStory is null ? null : CleanStory(rawStory);
                ordered.Add((entry.Number!.Value, story));
                if (story is not null)
                {
                    stories[entry.Number.Value] = story;
                }

                int row = stop is int at && index >= at ? index + 1 : index;
                (entry.Mark switch
                {
                    " " => open,
                    "?" => approval,
                    "h" => user,
                    _ => done,
                }).Add(entry with { Line = row });
                index += 1;
            }

            return (new Backlog(open, approval, user, done) { StopLine = stop }, Version(items, stopElement: stop),
                new GithubStories(stories, ordered));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static BacklogEntry? Entry(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("number", out JsonElement numberElement)
            || numberElement.ValueKind != JsonValueKind.Number
            || !numberElement.TryGetInt32(out int number)
            || number < 1
            || Text(item, "mark") is not string mark
            || !Marks.Contains(mark)
            || Text(item, "title") is not string rawTitle)
        {
            return null;
        }

        if (!Optional(item, "after", out string? after) || !Optional(item, "category", out string? category)
            || !Optional(item, "job", out string? job))
        {
            return null;
        }

        string title = ClaimWatcher.Clean(rawTitle, MaxTitleLength);
        string cleanJob = job is null ? "" : ClaimWatcher.Clean(job, MaxJobLength);
        string rest = mark == "x" && cleanJob.Length > 0 ? "→ " + cleanJob : "";
        List<BacklogDependency> dependencies = after is null ? [] : BacklogParser.ParseAfter(after);
        string? validCategory = StoryCategory.IsName(category) ? category : null;
        return new BacklogEntry(title, rest, number, mark, null, dependencies)
        {
            Category = validCategory,
            Severity = SeverityOf(item, validCategory),
        };
    }

    /// <summary>The item's <c>severity</c> when it is a string, the item's category is <c>security</c> and the value
    /// is one of <see cref="StorySeverity.Levels"/>; any other value is <c>null</c> and never fails the read.</summary>
    private static string? SeverityOf(JsonElement item, string? category)
    {
        string? severity = Text(item, "severity");
        return string.Equals(category, "security", StringComparison.Ordinal) && StorySeverity.IsLevel(severity)
            ? severity
            : null;
    }

    private static string? Text(JsonElement item, string name)
    {
        return item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>A missing or <c>null</c> field is <c>null</c> and fine; one that is there must be a string.</summary>
    private static bool Optional(JsonElement item, string name, out string? value)
    {
        value = null;
        if (!item.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString();
        return true;
    }

    /// <summary>The story without Unicode category C characters except <c>\n</c> and tab, cut to at most
    /// <see cref="MaxStoryLength"/> UTF-16 characters without splitting a surrogate pair.</summary>
    internal static string CleanStory(string value)
    {
        StringBuilder text = new(Math.Min(value.Length, MaxStoryLength));
        for (int index = 0; index < value.Length; index++)
        {
            if (!Rune.TryGetRuneAt(value, index, out Rune rune))
            {
                // A lone surrogate: category C.
                continue;
            }

            if (rune.Utf16SequenceLength == 2)
            {
                index++;
            }

            if (rune.Value != '\n' && rune.Value != '\t' && ClaimWatcher.IsOther(Rune.GetUnicodeCategory(rune)))
            {
                continue;
            }

            if (text.Length + rune.Utf16SequenceLength > MaxStoryLength)
            {
                break;
            }

            text.Append(rune.ToString());
        }

        return text.ToString();
    }

    private static string Version(JsonElement items, int? stopElement)
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("items");
            writer.WriteStartArray();
            foreach (JsonElement item in items.EnumerateArray())
            {
                writer.WriteStartObject();
                foreach (JsonProperty property in item.EnumerateObject())
                {
                    if (!string.Equals(property.Name, "story", StringComparison.Ordinal))
                    {
                        property.WriteTo(writer);
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            if (stopElement is int stop)
            {
                writer.WriteNumber("stop", stop);
            }
            else
            {
                writer.WriteNull("stop");
            }

            writer.WriteEndObject();
        }

        return SafeFileReader.Version(buffer.ToArray());
    }

    /// <summary>One project's read state: the running read, the one queued after it, how many asks wait for that,
    /// and the last result.</summary>
    private sealed class Slot
    {
        public readonly object Gate = new();

        public TaskCompletionSource? Running;

        public TaskCompletionSource? Queued;

        public int Asks;

        private GithubBacklog state = GithubBacklog.Loading;

        public GithubBacklog State
        {
            get => Volatile.Read(ref state);
            set => Volatile.Write(ref state, value);
        }
    }
}

/// <summary>A gate that lets exactly one caller through: <see cref="TryEnter"/> is true the first time and false
/// after, also across threads.</summary>
internal sealed class OnceGate
{
    private int entered;

    /// <summary>True for the first call only.</summary>
    public bool TryEnter()
    {
        return Interlocked.Exchange(ref entered, 1) == 0;
    }
}
