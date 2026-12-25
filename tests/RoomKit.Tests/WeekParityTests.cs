using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace RoomKit.Tests;

/// <summary>AC-1: <see cref="WeekPlanReader"/> against what the factory's job.py printed for the same files
/// (<c>WeekCases/README.md</c>). Each case's <c>root/</c> is copied to its own temp root outside any git repo, its
/// <c>develop/</c> to a second one, and the result must equal the expected JSON exactly. A case with <c>github/</c>
/// resolves over the snapshot of a sample app whose fake job.py prints those files (AC-1, AC-3, AC-6).</summary>
public sealed class WeekParityTests
{
    /// <summary>The cases the spec asks for at least.</summary>
    public static readonly string[] Required =
    [
        "tasks", "jobs", "refs-missing", "releases-no-repo", "list", "invalid-unknown-key", "invalid-format-float",
        "invalid-monday", "invalid-name-mismatch", "invalid-done-with-ref", "invalid-ref-long",
        "github",
    ];

    /// <summary>The day the cases are read on: Thursday of week 202649.</summary>
    internal static readonly DateOnly Today = new(2026, 12, 3);

    /// <summary>The job files of the factory's own layout, as in the cases.</summary>
    internal static readonly WeekJobFiles FactoryJobs = new("factory/jobs", "state.json");

    public static string CasesFolder => Path.Combine(AppContext.BaseDirectory, "WeekCases");

    public static TheoryData<string> Cases()
    {
        return [.. Names()];
    }

    private static IEnumerable<string> Names()
    {
        return Directory.GetDirectories(CasesFolder).Select(folder => Path.GetFileName(folder))
            .Order(StringComparer.Ordinal);
    }

    [Fact]
    public void EveryRequiredCaseIsThere()
    {
        Assert.Subset(Names().ToHashSet(), Required.ToHashSet());
        Assert.True(File.Exists(Path.Combine(CasesFolder, "README.md")));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Case_MatchesJobPy(string name)
    {
        string folder = Path.Combine(CasesFolder, name);
        using TempFactoryRoot root = new();
        using TempFactoryRoot develop = new();
        RepoCopy.CopyFolder(Path.Combine(folder, "root"), root.Path);
        string developRoot = Path.Combine(develop.Path, "develop");
        if (Directory.Exists(Path.Combine(folder, "develop")))
        {
            RepoCopy.CopyFolder(Path.Combine(folder, "develop"), developRoot);
        }

        JsonObject spec = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "case.json")))!;
        WeekPlanReader reader = new(root.Path, null, developRoot, FactoryJobs);

        IReadOnlyList<WeekEntry> weeks = reader.ListWeeks(Today)!;
        JsonArray rows = [.. weeks.Select(entry => (JsonNode?)new JsonObject
        {
            ["week"] = entry.Week,
            ["from"] = entry.From,
            ["to"] = entry.To,
        })];
        JsonArray expectedList = (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "expected-list.json")))!;
        JsonArray full = WeekPlans.ListPlans(Path.Combine(root.Path, "plans"), Today)!;
        foreach (JsonNode? row in full)
        {
            Assert.True(((JsonObject)row!).Remove("current"));
        }

        // job.py's rows, file names included, from the internal list; WeekEntry drops only the file.
        AssertSame(expectedList, full);
        foreach (JsonNode? row in expectedList)
        {
            Assert.True(((JsonObject)row!).Remove("file"));
        }

        AssertSame(expectedList, rows);

        string week = (string)spec["week"]!;
        GithubBacklogs? github = await Github(folder, root.Path);
        JsonObject? resolved = github is null
            ? await reader.ResolveJson(week)
            : (await reader.Resolve(week, WeekReads.None, github))?.Plan;
        if (spec["fails"]?.GetValue<bool>() == true)
        {
            Assert.Null(resolved);
            Assert.False(File.Exists(Path.Combine(folder, "expected.json")));
            WeekAnswer answer = await reader.Answer(week, Today);
            Assert.Equal(502, answer.StatusCode);
            Assert.Equal("{\"error\":\"week_failed\"}", answer.ErrorBody);
            Assert.Null(answer.Response);
            return;
        }

        Assert.NotNull(resolved);
        AssertSame(JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "expected.json")))!, resolved);
        if (github is not null)
        {
            // The answer over the same snapshot is 200 with the typed form of that plan.
            WeekAnswer answer = await reader.Answer(week, Today, github);
            Assert.Equal(200, answer.StatusCode);
            Assert.Null(answer.ErrorBody);
            Assert.Equal(
                System.Text.Json.JsonSerializer.Serialize(WeekPlanReader.ReadPlan(resolved.ToJsonString())),
                System.Text.Json.JsonSerializer.Serialize(answer.Response!.Plan));
        }
    }

    /// <summary>The GitHub backlogs of a case: <c>null</c> without a <c>github/</c> folder; else the snapshot of a
    /// sample app over the case's root whose fake job.py prints <c>github/&lt;P&gt;.json</c> for
    /// <c>backlog show</c> of P, taken once every one of those projects is ready.</summary>
    internal static async Task<GithubBacklogs?> Github(string folder, string root)
    {
        string shows = Path.Combine(folder, "github");
        if (!Directory.Exists(shows))
        {
            return null;
        }

        Dictionary<string, string> outputs = Directory.GetFiles(shows, "*.json")
            .ToDictionary(file => Path.GetFileNameWithoutExtension(file), File.ReadAllText, StringComparer.Ordinal);
        await using SampleServerFactory factory = new(root);
        factory.JobPy.Respond = (arguments, _) =>
            FakeJobPy.IsShow(arguments) && ShowProject(arguments) is string project
            && outputs.TryGetValue(project, out string? output)
                ? FakeJobPy.Exit(0, output)
                : FakeJobPy.Exit(1);
        using HttpClient client = await factory.TokenClient();
        GithubBacklogReader reader = factory.Services.GetRequiredService<GithubBacklogReader>();
        FakeJobPy.WaitUntil(() => outputs.Keys.All(project => reader.State(project).IsReady),
            "every GitHub project of the case reads IsReady");
        GithubBacklogs snapshot = reader.Snapshot();
        await factory.Stop();
        return snapshot;
    }

    /// <summary>The <c>P</c> of a <c>--project=P</c> argument, or <c>null</c>.</summary>
    internal static string? ShowProject(IReadOnlyList<string> arguments)
    {
        const string Prefix = "--project=";
        return arguments.FirstOrDefault(argument => argument.StartsWith(Prefix, StringComparison.Ordinal))
            ?[Prefix.Length..];
    }

    /// <summary>The release lines of a case run git in the temp root, which is in no repo: all <c>missing</c>.
    /// </summary>
    [Fact]
    public void TempRootsAreOutsideAnyGitRepo()
    {
        using TempFactoryRoot root = new();
        DirectoryInfo? current = new(root.Path);
        while (current is not null)
        {
            Assert.False(Path.Exists(Path.Combine(current.FullName, ".git")), current.FullName);
            current = current.Parent;
        }
    }

    private static void AssertSame(JsonNode expected, JsonNode actual)
    {
        JsonNode? reparsed = JsonNode.Parse(actual.ToJsonString());
        Assert.True(JsonNode.DeepEquals(expected, reparsed), expected.ToJsonString() + "\n" + reparsed!.ToJsonString());
    }
}
