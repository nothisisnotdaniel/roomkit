using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RoomKit;

/// <summary>One finished (or timed-out) <c>job.py</c> run: its exit code (<c>-1</c> when it timed out or could not
/// start), its stdout and stderr, and whether it ran past its timeout.</summary>
public sealed record JobPyResult(int ExitCode, string Stdout, string Stderr, bool TimedOut = false)
{
    /// <summary>A run that timed out (or was cancelled when the host stopped).</summary>
    public static readonly JobPyResult Timeout = new(-1, "", "", true);
}

/// <summary>Runs <c>&lt;FactoryRoot&gt;/factory/tools/job.py</c> with an argument list. The factory module registers
/// the real runner; an app (or its tests) may register its own in its <see cref="RoomServices"/> hook, and the last
/// registration wins. Requests never get one.</summary>
public interface IJobPyRunner
{
    /// <summary>Runs job.py with <paramref name="arguments"/> (no shell) and returns its result. When
    /// <paramref name="cancellation"/> is cancelled the run stops: the process is killed and the call returns a
    /// timed-out result or throws <see cref="OperationCanceledException"/>.</summary>
    public Task<JobPyResult> Run(IReadOnlyList<string> arguments, CancellationToken cancellation);

    /// <summary>Runs job.py with <paramref name="arguments"/> (no shell) and <paramref name="input"/> as its standard
    /// input (UTF-8 without BOM, then closed), under the same rules as <see cref="Run(IReadOnlyList{string},
    /// CancellationToken)"/>. A runner that does not implement it answers exit <c>-1</c> with stderr
    /// <c>this runner takes no input</c> and runs nothing.</summary>
    public Task<JobPyResult> Run(IReadOnlyList<string> arguments, string input, CancellationToken cancellation)
    {
        return Task.FromResult(new JobPyResult(-1, "", JobPy.NoInput));
    }
}

/// <summary>The <c>job.py</c> rules RoomKit shares: the config key of the interpreter, the named timeouts, the bounded
/// run and the cleaning of the stderr text a response may show.</summary>
internal static partial class JobPy
{
    /// <summary>The config key of the Python interpreter (ASP.NET config, by default also the environment
    /// variable); <c>python3</c> when unset (<c>python</c> on Windows).</summary>
    public const string ConfigKey = "FACTORY_PYTHON";

    /// <summary>The longest a <c>backlog show</c> may run.</summary>
    public static readonly TimeSpan ShowTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The longest a write (<c>backlog move|stop|approve|done|drop|title|story|note|capture</c>,
    /// <c>unstop</c>, <c>add</c>, <c>category</c>) may run.</summary>
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(120);

    /// <summary>The stderr of a runner that takes no standard input
    /// (<see cref="IJobPyRunner.Run(IReadOnlyList{string}, string, CancellationToken)"/>).</summary>
    public const string NoInput = "this runner takes no input";

    /// <summary>Most characters of an <c>error</c> or <c>message</c> taken from job.py's stderr.</summary>
    public const int MaxMessageLength = 300;

    /// <summary>job.py's path under the factory root.</summary>
    public static string ScriptPath(string factoryRoot)
    {
        return Path.Combine(factoryRoot, "factory", "tools", "job.py");
    }

    /// <summary>The interpreter: the configured value when set, else the platform's default.</summary>
    public static string Interpreter(string? configured)
    {
        return string.IsNullOrWhiteSpace(configured) ? (OperatingSystem.IsWindows() ? "python" : "python3") : configured;
    }

    /// <summary>Runs job.py through <paramref name="runner"/> with a timeout on <paramref name="time"/>; a run past it
    /// (or cancelled by <paramref name="stopping"/>) comes back as <see cref="JobPyResult.Timeout"/>, never as an
    /// exception.</summary>
    public static Task<JobPyResult> Run(
        IJobPyRunner runner, TimeProvider time, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken stopping)
    {
        return Run(runner, time, arguments, null, timeout, stopping);
    }

    /// <summary>Like <see cref="Run(IJobPyRunner, TimeProvider, IReadOnlyList{string}, TimeSpan,
    /// CancellationToken)"/>, with <paramref name="input"/> as the standard input when it is not <c>null</c>.</summary>
    public static async Task<JobPyResult> Run(
        IJobPyRunner runner,
        TimeProvider time,
        IReadOnlyList<string> arguments,
        string? input,
        TimeSpan timeout,
        CancellationToken stopping)
    {
        using CancellationTokenSource limit = new(timeout, time);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, stopping);
        try
        {
            return input is null
                ? await runner.Run(arguments, linked.Token)
                : await runner.Run(arguments, input, linked.Token);
        }
        catch (OperationCanceledException)
        {
            return JobPyResult.Timeout;
        }
    }

    /// <summary>What a masked secret becomes in a message.</summary>
    public const string Masked = "***";

    /// <summary>The last non-empty line of <paramref name="stderr"/>, cleaned like
    /// <see cref="ClaimWatcher.Clean(string)"/> (no Unicode category C characters, trimmed), with secrets masked
    /// (<see cref="Mask"/>) and capped at <see cref="MaxMessageLength"/> characters; empty when there is none.</summary>
    public static string LastLine(string stderr)
    {
        string[] lines = stderr.Split('\n');
        for (int index = lines.Length - 1; index >= 0; index--)
        {
            // Masked before the cap, so a cut never leaves a token's start behind, and after the cleaning, so a
            // control character inside a token cannot hide it.
            string line = Mask(ClaimWatcher.Clean(Mask(lines[index]), MaxMessageLength));
            if (line.Length > 0)
            {
                return line;
            }
        }

        return "";
    }

    /// <summary><paramref name="text"/> with GitHub tokens (<c>ghp_</c>, <c>gho_</c>, <c>ghu_</c>, <c>ghs_</c>,
    /// <c>ghr_</c>, <c>github_pat_</c>) and the credentials of a URL (<c>https://user:secret@host</c>) replaced by
    /// <see cref="Masked"/>.</summary>
    public static string Mask(string text)
    {
        string tokensMasked = TokenPattern().Replace(text, Masked);
        return UrlCredentialsPattern().Replace(tokensMasked, "${scheme}" + Masked + "@");
    }

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{8,}|github_pat_[A-Za-z0-9_]{8,})", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"(?<scheme>[A-Za-z][A-Za-z0-9+.-]*://)[^/\s@]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UrlCredentialsPattern();
}

/// <summary>The real runner: starts the interpreter from <see cref="JobPy.ConfigKey"/> with job.py's path and the
/// argument list (no shell), in the factory root, with stdin closed at once or, for a run with input, after that input
/// is written (UTF-8 without BOM). Each output stream is read up to
/// <see cref="MaxOutputChars"/> characters (the rest is drained and dropped, which makes the stdout invalid JSON). The
/// timeout covers the run and the reads of its output (a child that keeps the pipes open after job.py exits); on
/// cancellation the process tree is killed.</summary>
internal sealed class ProcessJobPyRunner : IJobPyRunner
{
    /// <summary>Most characters kept of each output stream.</summary>
    public const int MaxOutputChars = 8 * 1024 * 1024;

    private readonly string root;

    private readonly string interpreter;

    public ProcessJobPyRunner(FactoryRoot root, IConfiguration configuration)
    {
        this.root = root.Path;
        interpreter = JobPy.Interpreter(configuration[JobPy.ConfigKey]);
    }

    public Task<JobPyResult> Run(IReadOnlyList<string> arguments, CancellationToken cancellation)
    {
        return Start(arguments, null, cancellation);
    }

    public Task<JobPyResult> Run(IReadOnlyList<string> arguments, string input, CancellationToken cancellation)
    {
        return Start(arguments, input, cancellation);
    }

    private async Task<JobPyResult> Start(IReadOnlyList<string> arguments, string? input, CancellationToken cancellation)
    {
        ProcessStartInfo start = new(interpreter)
        {
            WorkingDirectory = root,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        start.ArgumentList.Add(JobPy.ScriptPath(root));
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = new() { StartInfo = start };
        try
        {
            if (!process.Start())
            {
                return new JobPyResult(-1, "", "job.py could not be started");
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new JobPyResult(-1, "", "job.py could not be started");
        }

        Task<string> output = ReadCapped(process.StandardOutput);
        Task<string> error = ReadCapped(process.StandardError);
        try
        {
            // The outputs are read while the input is written, so a script that prints a lot before it reads
            // cannot block the write.
            await WriteInput(process.StandardInput, input, cancellation);
            await process.WaitForExitAsync(cancellation);

            // A child job.py left behind can hold the pipes open after it exits: the reads share the bound.
            return new JobPyResult(
                process.ExitCode, await output.WaitAsync(cancellation), await error.WaitAsync(cancellation));
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            return JobPyResult.Timeout;
        }
    }

    /// <summary>Writes <paramref name="input"/> (when there is one) and closes stdin. A script that exits without
    /// reading it all breaks the pipe; its exit code then tells what happened.</summary>
    private static async Task WriteInput(StreamWriter stdin, string? input, CancellationToken cancellation)
    {
        try
        {
            if (input is not null)
            {
                await stdin.WriteAsync(input.AsMemory(), cancellation);
                await stdin.FlushAsync(cancellation);
            }
        }
        catch (IOException)
        {
            // The script closed its stdin early.
        }

        try
        {
            stdin.Close();
        }
        catch (IOException)
        {
            // The pipe is already broken.
        }
    }

    private static async Task<string> ReadCapped(StreamReader reader)
    {
        StringBuilder text = new();
        char[] buffer = new char[8192];
        int read;
        while ((read = await reader.ReadAsync(buffer)) > 0)
        {
            int room = MaxOutputChars - text.Length;
            if (room > 0)
            {
                text.Append(buffer, 0, Math.Min(room, read));
            }
        }

        return text.ToString();
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception
                                              or NotSupportedException)
        {
            // It already ended.
        }
    }
}

/// <summary>Which projects keep their backlog on GitHub: the rows of <c>factory/projects.json</c> whose
/// <c>backlog</c> is exactly <c>"github"</c>, the <c>factory</c> row too (the factory's own backlog then is a GitHub
/// backlog, read through <c>backlog show --project=factory</c>). A missing, unreadable, over-large or invalid file
/// counts every project, and the factory, as a file backlog.</summary>
internal static class GithubBacklogRows
{
    public const long MaxBytes = 1024 * 1024;

    public static string FilePath(string factoryRoot)
    {
        return Path.Combine(factoryRoot, "factory", "projects.json");
    }

    /// <summary>The names of the GitHub rows (ordinal).</summary>
    public static IReadOnlySet<string> Read(string factoryRoot)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        byte[]? bytes = SafeFileReader.ReadBytes(FilePath(factoryRoot), MaxBytes);
        if (bytes is null)
        {
            return names;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(SafeFileReader.Decode(bytes));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return names;
            }

            foreach (JsonProperty row in document.RootElement.EnumerateObject())
            {
                if (row.Value.ValueKind == JsonValueKind.Object
                    && row.Value.TryGetProperty("backlog", out JsonElement backlog)
                    && backlog.ValueKind == JsonValueKind.String
                    && string.Equals(backlog.GetString(), "github", StringComparison.Ordinal))
                {
                    names.Add(row.Name);
                }
            }
        }
        catch (JsonException)
        {
            names.Clear();
        }

        return names;
    }
}
