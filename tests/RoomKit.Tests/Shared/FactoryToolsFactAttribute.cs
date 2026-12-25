namespace RoomKit.Tests;

/// <summary>A <see cref="FactAttribute"/> that runs only with a factory root on this machine (<see cref="Root"/>), not
/// on Windows and with <c>python3</c> on <c>PATH</c>; skipped otherwise, so CI and a clone without the factory pass.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class FactoryToolsFactAttribute : FactAttribute
{
    /// <summary>The variable that names the factory root to check against.</summary>
    public const string RootVariable = "ROOMKIT_FACTORY_ROOT";

    public FactoryToolsFactAttribute()
    {
        Skip = PythonSkip.SkipReason() ?? (Root() is null
            ? "needs a factory root (" + RootVariable + ", or a parent of the repo folder with factory/tools/job.py)"
            : null);
    }

    /// <summary>The factory root: <see cref="RootVariable"/> when set, else the first parent of the repo folder that
    /// has <c>factory/tools/job.py</c>; <c>null</c> without one.</summary>
    public static string? Root()
    {
        string? named = Environment.GetEnvironmentVariable(RootVariable);
        if (!string.IsNullOrEmpty(named))
        {
            return File.Exists(JobPy(named)) ? named : null;
        }

        for (DirectoryInfo? folder = new DirectoryInfo(RepoCopy.RepoFolder()).Parent; folder is not null; folder = folder.Parent)
        {
            if (File.Exists(JobPy(folder.FullName)))
            {
                return folder.FullName;
            }
        }

        return null;
    }

    private static string JobPy(string root)
    {
        return Path.Combine(root, "factory", "tools", "job.py");
    }
}
