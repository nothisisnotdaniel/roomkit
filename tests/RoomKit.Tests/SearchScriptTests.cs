using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace RoomKit.Tests;

/// <summary>The stale note of the backlog search in <c>search.js</c> (job 884): a failed live re-run
/// (<c>refreshSearch</c>) keeps the shown results and shows the fixed <c>Results may be out of date.</c> in the status
/// line, a good run clears it, an overtaken re-run shows nothing, and a failed run the user started shows only the
/// fixed error as before. Runs <c>Shared/SearchHarness.js</c> with <c>node</c>: it loads the real <c>search.js</c> into
/// a <c>node:vm</c> context with a stub document and a scripted <c>authFetch</c>, and awaits the promise each run
/// returns, never a timer. The harness is copied into this test's own temp folder (deleted on dispose) and node must
/// exit within <see cref="NodeExitTimeout"/>.</summary>
public sealed class SearchScriptTests : IDisposable
{
    private const string Stale = "Results may be out of date.";
    private const string Failed = "Can't search right now.";

    private static readonly TimeSpan NodeExitTimeout = TimeSpan.FromSeconds(60);

    private readonly string folder =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "roomkit-search-" + Guid.NewGuid().ToString("N"))).FullName;

    [Theory]
    [InlineData("live_status400")]
    [InlineData("live_thrown")]
    [InlineData("live_badShape")]
    public void FailedLiveRerun_KeepsTheResults_AndShowsTheNote(string name)
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;
        JsonElement run = root.GetProperty(name);

        Assert.Equal(Stale, root.GetProperty("texts").GetProperty("stale").GetString());
        Assert.False(run.GetProperty("returned").GetBoolean());
        Assert.Equal(Stale, run.GetProperty("status").GetString());
        Assert.False(run.GetProperty("statusHidden").GetBoolean());
        Assert.True(run.GetProperty("sameNodes").GetBoolean());
        Assert.Equal(ResultItems(root.GetProperty("good")), ResultItems(run));
        Assert.Equal(2, ResultItems(run).Length);
    }

    [Fact]
    public void OvertakenLiveRerun_ShowsNoNote_AndKeepsTheNewerResults()
    {
        using JsonDocument result = Run();
        JsonElement run = result.RootElement.GetProperty("overtaken");

        Assert.Equal("", run.GetProperty("status").GetString());
        Assert.True(run.GetProperty("statusHidden").GetBoolean());
        Assert.True(run.GetProperty("sameNodes").GetBoolean());
        Assert.Equal(["#1 Item 1"], ResultItems(run));
    }

    [Fact]
    public void GoodLiveRerun_ClearsTheNote()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(Stale, root.GetProperty("noteBeforeLive").GetProperty("status").GetString());
        JsonElement run = root.GetProperty("goodLive");
        Assert.True(run.GetProperty("returned").GetBoolean());
        Assert.Equal("", run.GetProperty("status").GetString());
        Assert.True(run.GetProperty("statusHidden").GetBoolean());
        Assert.Equal(["#1 Item 1", "#2 Item 2"], ResultItems(run));
    }

    [Fact]
    public void GoodUserRun_ClearsTheNote_AndShowsTheCount()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(Stale, root.GetProperty("noteBeforeUser").GetProperty("status").GetString());
        JsonElement run = root.GetProperty("goodUser");
        Assert.Equal("Showing 2 of 5.", run.GetProperty("status").GetString());
        Assert.False(run.GetProperty("statusHidden").GetBoolean());
        Assert.Equal(["#1 Item 1", "#2 Item 2"], ResultItems(run));
    }

    [Theory]
    [InlineData("userFailNoNote")]
    [InlineData("userFailAfterNote")]
    public void FailedUserRun_ShowsOnlyTheFixedError_AsBefore(string name)
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(Stale, root.GetProperty("noteBeforeUserFail").GetProperty("status").GetString());
        JsonElement run = root.GetProperty(name);
        Assert.False(run.GetProperty("returned").GetBoolean());
        Assert.Equal("", run.GetProperty("status").GetString());
        Assert.True(run.GetProperty("statusHidden").GetBoolean());
        JsonElement node = run.GetProperty("results").EnumerateArray().Single();
        Assert.Equal("p", node.GetProperty("tag").GetString());
        Assert.Equal("error", node.GetProperty("className").GetString());
        Assert.Equal(Failed, node.GetProperty("text").GetString());
    }

    [Fact]
    public void Note_NamesNoToolOrSyntax_AndNoServerTextIsShown()
    {
        using JsonDocument result = Run();
        string all = result.RootElement.GetRawText();

        foreach (string part in new[] { "/", "#", "(", ")", ".js", ".py", "`", "api" })
        {
            Assert.DoesNotContain(part, Stale, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("server text", all, StringComparison.Ordinal);
        Assert.DoesNotContain("invalid", all, StringComparison.Ordinal);
        Assert.Equal(0, result.RootElement.GetProperty("leftAnswers").GetInt32());
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The head texts (number and title) of the items in the run's result list, or none when it shows no list.</summary>
    private static string[] ResultItems(JsonElement run)
    {
        JsonElement[] nodes = [.. run.GetProperty("results").EnumerateArray()];
        JsonElement? list = nodes.Cast<JsonElement?>().FirstOrDefault(
            node => string.Equals(node!.Value.GetProperty("tag").GetString(), "ul", StringComparison.Ordinal));
        if (list is null)
        {
            return [];
        }

        return [.. list.Value.GetProperty("children").EnumerateArray().Select(row => row.GetProperty("children")
            .EnumerateArray()
            .Single(child => (child.GetProperty("className").GetString() ?? "").Contains("search-head", StringComparison.Ordinal))
            .GetProperty("text").GetString()!)];
    }

    /// <summary>Copies the harness into the temp folder, writes the scenario next to it, runs node and returns the
    /// JSON it printed; fails the test when node is missing, does not exit in time or fails.</summary>
    private JsonDocument Run()
    {
        string harness = Path.Combine(folder, "SearchHarness.js");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Shared", "SearchHarness.js"), harness);
        string file = Path.Combine(folder, "scenario.json");
        string wwwroot = Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit", "wwwroot");
        File.WriteAllText(file, JsonSerializer.Serialize(new Dictionary<string, string> { ["wwwroot"] = wwwroot }));

        ProcessStartInfo start = new("node")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(harness);
        start.ArgumentList.Add(file);

        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Win32Exception error)
        {
            Assert.Fail("SearchScriptTests needs node on PATH: " + error.Message);
            throw;
        }

        using (process)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(NodeExitTimeout))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("the search harness did not exit within " + NodeExitTimeout);
            }

            process.WaitForExit();
            Assert.True(output.Wait(NodeExitTimeout) && errors.Wait(NodeExitTimeout),
                "the search harness output was not read within " + NodeExitTimeout);
            Assert.True(process.ExitCode == 0, "the search harness failed: " + errors.Result);
            return JsonDocument.Parse(output.Result);
        }
    }
}
