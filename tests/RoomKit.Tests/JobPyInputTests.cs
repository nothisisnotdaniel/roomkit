using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace RoomKit.Tests;

/// <summary>A job.py write with standard input (<c>backlog story</c>): a runner without the input member answers exit
/// <c>-1</c> without running anything, and <see cref="ProcessJobPyRunner"/> writes the input to the script's stdin as
/// UTF-8 without BOM and closes it. The real runner starts a <c>/bin/sh</c> script from this test's own temp folder
/// (deleted on dispose) as <c>FACTORY_PYTHON</c>; each run is awaited with <see cref="JobPy.WriteTimeout"/>.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class JobPyInputTests : IDisposable
{
    private readonly string folder = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "roomkit-jobpy-input-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task RunnerWithoutTheInputMember_AnswersMinusOneAndRunsNothing()
    {
        CountingRunner runner = new();

        JobPyResult result = await JobPy.Run(
            runner, TimeProvider.System, ["backlog", "story"], "# New\n", JobPy.WriteTimeout, CancellationToken.None);

        Assert.Equal(-1, result.ExitCode);
        Assert.Equal("this runner takes no input", result.Stderr);
        Assert.False(result.TimedOut);
        Assert.Equal(0, runner.Runs);
    }

    [UnixFact]
    public async Task ProcessRunner_PassesTheInputToStdin()
    {
        ProcessJobPyRunner runner = Runner();
        const string Input = "# Neu äö\n\n-- not an option\n";

        JobPyResult result = await JobPy.Run(
            runner, TimeProvider.System, ["backlog", "story"], Input, JobPy.WriteTimeout, CancellationToken.None);

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Input, result.Stdout);
    }

    [UnixFact]
    public async Task ProcessRunner_WithoutInput_ClosesStdinAtOnce()
    {
        ProcessJobPyRunner runner = Runner();

        JobPyResult result = await JobPy.Run(
            runner, TimeProvider.System, ["backlog", "approve"], JobPy.WriteTimeout, CancellationToken.None);

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("", result.Stdout);
    }

    /// <summary>A factory root in the temp folder whose "interpreter" is a script that copies stdin to
    /// stdout.</summary>
    private ProcessJobPyRunner Runner()
    {
        Directory.CreateDirectory(Path.Combine(folder, "factory", "tools"));
        File.WriteAllText(Path.Combine(folder, "factory", "tools", "job.py"), "");
        string script = Path.Combine(folder, "echo-stdin.sh");
        File.WriteAllText(script, "#!/bin/sh\nexec cat\n", new UTF8Encoding(false));
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [JobPy.ConfigKey] = script })
            .Build();
        return new ProcessJobPyRunner(new FactoryRoot(folder), configuration);
    }

    /// <summary>A runner that implements only the call without input and counts its runs.</summary>
    private sealed class CountingRunner : IJobPyRunner
    {
        public int Runs { get; private set; }

        public Task<JobPyResult> Run(IReadOnlyList<string> arguments, CancellationToken cancellation)
        {
            Runs += 1;
            return Task.FromResult(new JobPyResult(0, "", ""));
        }
    }
}
