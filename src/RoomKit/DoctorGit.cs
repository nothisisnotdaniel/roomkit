namespace RoomKit;

/// <summary>The git calls of <see cref="DoctorCheck"/>: one fixed, read-only argument list per call, chosen by the
/// check (never by a request). Registered by <see cref="FactoryModule"/> as <see cref="ProcessDoctorGit"/>; a test
/// may register its own in the app's service hook (the last registration wins).</summary>
internal interface IDoctorGit
{
    public Task<GitResult> Run(string folder, IReadOnlyList<string> arguments, TimeSpan timeout);
}

/// <summary>The real git: <see cref="ProjectGit.Run"/>, unchanged.</summary>
internal sealed class ProcessDoctorGit : IDoctorGit
{
    public static readonly ProcessDoctorGit Instance = new();

    public Task<GitResult> Run(string folder, IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        return ProjectGit.Run(folder, arguments, timeout);
    }
}
