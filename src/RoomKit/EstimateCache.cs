using System.Text;

namespace RoomKit;

/// <summary>The estimates of the backlogs endpoint, kept between requests: built from every past job and story (see
/// <see cref="EstimateReader"/>) the first time they are asked for and again only when the fingerprint of what they
/// are built from changes. The fingerprint uses only <see cref="NoFollowStat"/> (no file is read for it): the job
/// folder names and each one's state file in the root's jobs folder and the records clone's, <c>records.json</c>,
/// the project folders with their <c>CLAUDE.md</c>, every project's and the factory's <c>backlog/*.md</c>
/// (<see cref="ChangeFingerprint.Stories"/>) and each GitHub backlog's state and stories. Without
/// <see cref="FactoryModule.EstimateStateFile"/> it is off: it gives no estimate and reads nothing.</summary>
internal sealed class EstimateCache
{
    private readonly string root;

    private readonly string jobsFolder;

    private readonly string? stateFile;

    private readonly string? recordsDir;

    private readonly string? developDir;

    private readonly Lock gate = new();

    private string? fingerprint;

    private Built? built;

    /// <summary>A cache over the factory root, with job states at <c>&lt;root&gt;/&lt;jobsFolder&gt;/&lt;id&gt;/&lt;stateFile&gt;</c>;
    /// <paramref name="stateFile"/> <c>null</c> turns it off.</summary>
    public EstimateCache(string root, string jobsFolder, string? stateFile, string? recordsDir, string? developDir)
    {
        this.root = root;
        this.jobsFolder = jobsFolder;
        this.stateFile = stateFile;
        this.recordsDir = recordsDir;
        this.developDir = developDir;
    }

    /// <summary>Whether estimates are on.</summary>
    public bool IsOn => stateFile is not null;

    /// <summary>How many times the estimates were built (for tests).</summary>
    internal int Builds { get; private set; }

    /// <summary>The estimate of an open or approval item of <paramref name="project"/> with the story link
    /// <paramref name="link"/> (for a GitHub backlog the item's <c>backlog/&lt;nnn&gt;-&lt;slug&gt;.md</c>), or
    /// <c>null</c> when estimates are off or no past job exists (group <c>none</c>).</summary>
    public Func<string, string, BacklogEstimate?> For(GithubBacklogs github)
    {
        if (stateFile is null)
        {
            return (_, _) => null;
        }

        Built current = Current(github);
        return (project, link) =>
        {
            BacklogEstimate estimate = current.Estimate(project, link);
            return estimate.Group == BacklogEstimate.NoneGroup ? null : estimate;
        };
    }

    /// <summary>The past jobs and estimates for now, rebuilt when the fingerprint changed.</summary>
    private Built Current(GithubBacklogs github)
    {
        EstimateReader reader = Reader(github);
        string now = Fingerprint(reader, github);
        lock (gate)
        {
            if (built is null || fingerprint != now)
            {
                built = new Built(reader, reader.History());
                fingerprint = now;
                Builds++;
            }

            return built;
        }
    }

    private EstimateReader Reader(GithubBacklogs github)
    {
        return new EstimateReader(root, jobsFolder, stateFile!, recordsDir, developDir, github);
    }

    /// <summary>The fingerprint of every input of the estimates (stat only, no link followed).</summary>
    internal string Fingerprint(EstimateReader reader, GithubBacklogs github)
    {
        StringBuilder text = new();
        Jobs(text, "jobs", reader.RootJobs());
        ChangeFingerprint.Append(text, "records", NoFollowStat.Of(reader.RecordsFile));
        string? folderName = reader.RecordsFolderName();
        text.Append(folderName ?? "-").Append('\n');
        Jobs(text, "records-jobs", folderName is null ? null : reader.RecordsJobs(folderName));
        foreach (string project in reader.ProjectNames())
        {
            Project(text, reader, github, project);
        }

        Project(text, reader, github, "factory");
        return ChangeFingerprint.Hash(text);
    }

    private void Jobs(StringBuilder text, string label, string? folder)
    {
        text.Append(label).Append(' ').Append(folder ?? "-").Append('\n');
        if (folder is null)
        {
            return;
        }

        foreach (string name in EstimateReader.Names(folder).Order(StringComparer.Ordinal))
        {
            string path = Path.Combine(folder, name);
            ChangeFingerprint.Append(text, name, NoFollowStat.Of(path));
            ChangeFingerprint.Append(text, name + "/" + stateFile, NoFollowStat.Of(Path.Combine(path, stateFile!)));
        }
    }

    private static void Project(StringBuilder text, EstimateReader reader, GithubBacklogs github, string project)
    {
        text.Append("project ").Append(project).Append('\n');
        if (github.IsGithub(project))
        {
            GithubBacklog state = github.State(project);
            text.Append(state.Print()).Append('\0').Append(state.Stories.Print).Append('\n');
            return;
        }

        string folder = reader.ReadDir(project);
        ChangeFingerprint.Append(text, "CLAUDE.md", NoFollowStat.Of(Path.Combine(folder, "CLAUDE.md")));
        ChangeFingerprint.Append(
            text, ChangeFingerprint.BacklogFileName, NoFollowStat.Of(Path.Combine(folder, ChangeFingerprint.BacklogFileName)));
        text.Append(folder).Append('\n').Append(ChangeFingerprint.Stories(new ProjectFolder(project, folder))).Append('\n');
    }

    /// <summary>One build: the past jobs, and the estimate per (project, category), kept as asked.</summary>
    private sealed class Built(EstimateReader reader, List<PastJob> history)
    {
        private readonly Lock gate = new();

        private readonly Dictionary<(string Project, string? Category), BacklogEstimate> estimates = [];

        public BacklogEstimate Estimate(string project, string link)
        {
            lock (gate)
            {
                string? category = reader.Category(project, link);
                if (!estimates.TryGetValue((project, category), out BacklogEstimate? estimate))
                {
                    estimate = EstimateRules.For(history, project, category);
                    estimates[(project, category)] = estimate;
                }

                return estimate;
            }
        }
    }
}
