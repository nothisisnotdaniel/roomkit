namespace RoomKit;

/// <summary>The factory module's default <see cref="IPushBadgeSource"/>: the number of jobs blocked on the user (a
/// stage in <see cref="IJobFormat.BlockedStages"/>, ordinal), the in-app badge's rule, capped at
/// <see cref="PushPayload.MaxBadge"/> and 0 when none is blocked. Each call reads the jobs fresh through
/// <see cref="IJobFormat.ReadAll"/>; nothing is cached. A failing read throws, so the push sender sends without a
/// badge and logs only its fixed text.</summary>
internal sealed class FactoryPushBadge : IPushBadgeSource
{
    private readonly IJobFormat format;

    private readonly string root;

    public FactoryPushBadge(IJobFormat format, string root)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(root);
        this.format = format;
        this.root = root;
    }

    public Task<int?> Current(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        IReadOnlyList<string> blocked = format.BlockedStages;
        int count = format.ReadAll(root)
            .Count(job => job.Stage is not null && blocked.Contains(job.Stage, StringComparer.Ordinal));
        return Task.FromResult<int?>(Math.Min(count, PushPayload.MaxBadge));
    }
}
