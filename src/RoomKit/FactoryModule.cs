using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace RoomKit;

/// <summary>The opt-in factory features of a RoomKit app: pass one to <see cref="RoomKitApp.Run"/> or
/// <see cref="RoomKitApp.Create(string[], TextWriter, RoomKitOptions, Action{RoomRoutes}, Action{ListenOptions}?, FactoryModule?, Action{RoomServices}?)"/>.
/// It finds the factory root (<c>--FactoryRoot</c> or the parent of the folder holding the app's solution file; the app
/// stops with a fixed text without one), adds <see cref="FactoryRoot"/>, <see cref="FactoryBacklog"/>,
/// <see cref="BacklogWorktree"/> and the backlog write lock to the services, maps the backlogs, backlog change
/// (<c>POST</c>), story, search, inbox, tasks, history and doctor endpoints, serves <c>edit.js</c>, <c>counts.js</c>,
/// <c>search.js</c>, <c>capture.js</c>, <c>history.js</c>, <c>doctor.js</c> and <c>live.js</c>, and adds the job and
/// backlog push source, the <see cref="ClaimWatcher"/> (other machines' item claims) and the GitHub backlog watcher
/// (the backlogs of <c>projects.json</c> rows with <c>"backlog": "github"</c>, read through <c>job.py</c>). When the app
/// sets no <see cref="IPushBadgeSource"/> of its own, every push carries the number of jobs blocked on the user as its
/// <c>badge</c> (stages in <see cref="IJobFormat.BlockedStages"/>, at most 999). It needs
/// <see cref="RoomKitOptions.CaptureNote"/>. Without it none of these exist.</summary>
public sealed class FactoryModule
{
    /// <summary>The module's web files; an app without the module answers 404 for them.</summary>
    internal static readonly IReadOnlyList<string> WebFiles =
        ["/edit.js", "/counts.js", "/search.js", "/capture.js", "/history.js", "/doctor.js", "/live.js"];

    /// <summary>The module's <c>POST</c> routes.</summary>
    internal static readonly IReadOnlyList<string> PostRoutes = [BacklogChangeEndpoint.Route];

    /// <summary>The module for the factory's job format; a job format RoomKit can't use safely throws
    /// <see cref="ArgumentException"/>.</summary>
    public FactoryModule(IJobFormat jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        RoomContext.Check(jobs);
        Jobs = jobs;
    }

    /// <summary>How the factory keeps its jobs.</summary>
    public IJobFormat Jobs { get; }

    /// <summary>The file name of a job's state in each job folder of <see cref="IJobFormat.JobsFolderPath"/> (the
    /// factory's job state file), which turns on the backlog estimates (<see cref="BacklogEntry.Estimate"/>,
    /// docs/roomkit.md <c>## Estimates</c>); <c>null</c> (the default) leaves them off. Not one plain file name:
    /// <see cref="ArgumentException"/>.</summary>
    public string? EstimateStateFile
    {
        get;
        init => field = value is null ? null : WeekJobFiles.CheckName(value, nameof(EstimateStateFile));
    }

    /// <summary>The factory root, or <c>null</c> after writing <see cref="FactoryRootLocator.NotFoundText"/> when there
    /// is none.</summary>
    internal static string? FindRoot(IConfiguration configuration, TextWriter error)
    {
        string? root = FactoryRootLocator.Resolve(configuration["FactoryRoot"], AppContext.BaseDirectory);
        if (root is null)
        {
            error.WriteLine(FactoryRootLocator.NotFoundText);
        }

        return root;
    }

    /// <summary>The module's services: the root, the <see cref="EstimateCache"/>, the factory backlog, the write lock, the backlog worktrees next to
    /// the token file, the job.py runner and the doctor's git (each registered first, so one the app's hook registers
    /// wins), the <see cref="DoctorRunner"/>, the <see cref="GithubBacklogWatcher"/> and its public
    /// <see cref="GithubBacklogReader"/>, the job and backlog push source and the <see cref="ClaimWatcher"/> (which
    /// carries the GitHub watcher, so <see cref="ChangeFingerprint.Build"/> sees it).</summary>
    internal static void AddServices(RoomServices services, FactoryModule module, string root, string dataFolder)
    {
        FactoryRoot factoryRoot = new(root);
        services.Services.AddSingleton(factoryRoot);
        services.Services.AddSingleton(new EstimateCache(
            root, module.Jobs.JobsFolderPath, module.EstimateStateFile,
            services.Configuration[EstimateReader.RecordsConfigKey], services.Configuration[FactoryBacklog.ConfigKey]));
        services.Services.AddSingleton(new FactoryBacklog(root, services.Configuration[FactoryBacklog.ConfigKey]));
        services.Services.AddSingleton(new BacklogWriteLock());
        services.Services.AddSingleton(new BacklogWorktree(dataFolder, UnixOwner.CurrentUser()));
        services.Services.AddSingleton<IJobPyRunner>(new ProcessJobPyRunner(factoryRoot, services.Configuration));
        services.Services.AddSingleton<IDoctorGit>(ProcessDoctorGit.Instance);
        services.Services.AddSingleton<DoctorRunner>();
        services.Services.AddSingleton<GithubBacklogWatcher>();
        services.Services.AddHostedService(provider => provider.GetRequiredService<GithubBacklogWatcher>());
        services.Services.AddSingleton(
            provider => new GithubBacklogReader(provider.GetRequiredService<GithubBacklogWatcher>()));
        services.AddPushSource(
            provider => new FactoryPushSource(factoryRoot, provider.GetRequiredService<GithubBacklogWatcher>()));
        services.Services.AddSingleton(provider => new ClaimWatcher(
            factoryRoot, provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<ClaimWatcher>>())
        {
            Github = provider.GetRequiredService<GithubBacklogWatcher>(),
        });
        services.Services.AddHostedService(provider => provider.GetRequiredService<ClaimWatcher>());
    }

    /// <summary>Sets the module's default push badge, the blocked-job count of <paramref name="jobs"/> under
    /// <paramref name="root"/>, only when no <see cref="IPushBadgeSource"/> is registered yet. It runs after the app's
    /// service hook, so an app's own <see cref="RoomServices.SetPushBadge(IPushBadgeSource)"/> wins and never
    /// throws.</summary>
    internal static void AddPushBadge(RoomServices services, IJobFormat jobs, string root)
    {
        if (services.Services.Any(service => service.ServiceType == typeof(IPushBadgeSource)))
        {
            return;
        }

        services.SetPushBadge(new FactoryPushBadge(jobs, root));
    }

    /// <summary>Maps the module's endpoints.</summary>
    internal static void Map(WebApplication app)
    {
        BacklogsEndpoint.Map(app);
        StoryEndpoint.Map(app);
        InboxEndpoint.Map(app);
        TasksEndpoint.Map(app);
        HistoryEndpoint.Map(app);
        DoctorEndpoint.Map(app);
        SearchEndpoint.Map(app);
        BacklogChangeEndpoint.Map(app);
    }
}
