namespace RoomKit;

/// <summary>An app's read-only view of the GitHub backlogs the factory module keeps in memory (a
/// <c>projects.json</c> row with <c>"backlog": "github"</c>). Get it from the app's services. Its calls read memory
/// and <c>projects.json</c> only and never run job.py; the module reads each backlog on its own schedule.</summary>
public sealed class GithubBacklogReader
{
    private readonly GithubBacklogWatcher watcher;

    internal GithubBacklogReader(GithubBacklogWatcher watcher)
    {
        this.watcher = watcher;
    }

    /// <summary>The GitHub rows of <c>projects.json</c>, read now, each with its state at this moment.</summary>
    public GithubBacklogs Snapshot()
    {
        return watcher.Snapshot();
    }

    /// <summary>The project's last read: <see cref="GithubBacklog.Loading"/> before one finished (and for a project
    /// that is no GitHub row), else the ready backlog or the failure.</summary>
    public GithubBacklog State(string project)
    {
        return watcher.State(project);
    }
}
