using System.Diagnostics;

namespace RoomKit.Tests;

/// <summary>Runs a shell script with only the given environment and a fixed stdin, and waits for its exit.</summary>
internal static class ScriptRun
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(60);

    internal static (int Code, string Output, string Error) Run(
        string shell, string[] arguments, string workingFolder, IReadOnlyDictionary<string, string> environment, string input)
    {
        ProcessStartInfo start = new(shell)
        {
            WorkingDirectory = workingFolder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Clear();
        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        try
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The script may exit before it reads stdin (broken pipe).
        }

        if (!process.WaitForExit(ProcessTimeout))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail(string.Join(' ', arguments) + " did not exit within " + ProcessTimeout);
        }

        process.WaitForExit();
        return (process.ExitCode, output.Result, error.Result);
    }

    /// <summary>Runs <c>.github/scripts/<paramref name="script"/></c> with <c>/bin/sh</c> and
    /// <c>PATH=/usr/bin:/bin</c> only, in its own temp folder (deleted afterwards).</summary>
    internal static (int Code, string Output, string Error) GitHubScript(string script, string argument, string input)
    {
        string folder = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "roomkit-script-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            return Run(
                "/bin/sh",
                [Path.Combine(RepoCopy.RepoFolder(), ".github", "scripts", script), argument],
                folder,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = "/usr/bin:/bin" },
                input);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
