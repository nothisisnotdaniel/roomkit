using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace RoomKit.Tests;

/// <summary>The search box of <c>search.js</c> without a project select of its own (job 886 AC-2, AC-3, AC-10,
/// AC-11): the form has only the field and the Mark and Category selects, <c>setRoomKitSearchProject</c> sets the
/// project the next requests send (kept when called before the view is built; <c>""</c>, <c>null</c> and
/// <c>undefined</c> mean all projects, any other value changes nothing), a passed project alone sends nothing, and
/// <c>focusSearch()</c> after <c>showSearch()</c> focuses <c>#search-field</c> (the old <c>#search</c> link). Runs
/// <c>Shared/SearchProjectHarness.js</c> with <c>node</c>: it loads the real <c>search.js</c> into a
/// <c>node:vm</c> context with a stub document and a scripted <c>authFetch</c> that records the URLs, and awaits the
/// promise each step returns, never a timer. The harness is copied into this test's own temp folder (deleted on
/// dispose) and node must exit within <see cref="NodeExitTimeout"/>.</summary>
public sealed class SearchProjectScriptTests : IDisposable
{
    private static readonly TimeSpan NodeExitTimeout = TimeSpan.FromSeconds(60);

    private readonly string folder =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "roomkit-search-project-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Form_HasOnlyTheFieldAndTheMarkAndCategorySelects()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(
            ["backlog-search", "search-field", "search-mark", "search-category", "search-status", "search-results"],
            Strings(root.GetProperty("ids")));
        Assert.Equal(["search-mark", "search-category"], Strings(root.GetProperty("selects")));
        Assert.Equal(["Search backlogs", "Mark", "Category"], Strings(root.GetProperty("labels")));
        Assert.DoesNotContain("search-project", Strings(root.GetProperty("ids")));
        Assert.Empty(Urls(root.GetProperty("built")));
    }

    [Fact]
    public void FocusSearch_AfterShowSearch_FocusesTheField()
    {
        using JsonDocument result = Run();

        Assert.Equal("search-field", result.RootElement.GetProperty("focused").GetString());
    }

    [Fact]
    public void PassedProject_IsKeptFromBeforeTheBuild_AndSentWithTheNextQuery()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.True(root.GetProperty("beforeBuild").GetBoolean());
        JsonElement typed = root.GetProperty("typed");
        Assert.Equal(["/api/search?q=zebra&project=Alpha"], Urls(typed));
        Assert.Equal("Searching…", typed.GetProperty("requests")[0].GetProperty("status").GetString());
        Assert.True(typed.GetProperty("searching").GetBoolean());
    }

    [Fact]
    public void PassedProject_SearchesAgainAtOnce_AndEmptyNullOrUndefinedMeanAllProjects()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(["/api/search?q=zebra"], Urls(root.GetProperty("allProjects")));
        Assert.Equal(["/api/search?q=zebra&project=factory"], Urls(root.GetProperty("factory")));
        Assert.Equal(["/api/search?q=zebra"], Urls(root.GetProperty("nullProject")));
        Assert.Equal(["/api/search?q=zebra"], Urls(root.GetProperty("undefinedProject")));
        Assert.Equal(["/api/search?q=zebra&project=A%20b%26c"], Urls(root.GetProperty("encoded")));
        foreach (string name in new[] { "allProjects", "factory", "nullProject", "undefinedProject", "encoded" })
        {
            JsonElement step = root.GetProperty(name);
            Assert.Equal("Searching…", step.GetProperty("requests")[0].GetProperty("status").GetString());
            Assert.True(step.GetProperty("returned").GetBoolean());
        }
    }

    [Fact]
    public void OtherValues_ChangeNothing()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        JsonElement[] ignored = [.. root.GetProperty("ignored").EnumerateArray()];
        Assert.Equal(6, ignored.Length);
        Assert.All(ignored, step => Assert.Empty(Urls(step)));
        Assert.Equal(["/api/search?q=zebra&project=Gamma"], Urls(root.GetProperty("afterIgnored")));
    }

    [Fact]
    public void PassedProjectAlone_IsNoQuery_TheBacklogShows()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        foreach (string name in new[] { "projectAlone", "cleared", "clearedProject" })
        {
            JsonElement step = root.GetProperty(name);
            Assert.Empty(Urls(step));
            Assert.False(step.GetProperty("searching").GetBoolean());
        }
    }

    [Fact]
    public void MarkOrCategoryAlone_IsAQuery_WithThePassedProject()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(["/api/search?q=&mark=open&project=Gamma"], Urls(root.GetProperty("markOnly")));
        Assert.Equal(["/api/search?q=&project=Delta&category=bug"], Urls(root.GetProperty("categoryOnly")));
    }

    private static string[] Strings(JsonElement array)
    {
        return [.. array.EnumerateArray().Select(item => item.GetString()!)];
    }

    private static string[] Urls(JsonElement step)
    {
        return [.. step.GetProperty("requests").EnumerateArray().Select(request => request.GetProperty("url").GetString()!)];
    }

    private JsonDocument Run()
    {
        string harness = Path.Combine(folder, "SearchProjectHarness.js");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Shared", "SearchProjectHarness.js"), harness);
        string file = Path.Combine(folder, "scenario.json");
        string wwwroot = Path.Combine(RepoCopy.RepoFolder(), "src", "RoomKit", "wwwroot");
        File.WriteAllText(file, JsonSerializer.Serialize(new Dictionary<string, string> { ["wwwroot"] = wwwroot }));

        ProcessStartInfo start = new("node")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // node writes UTF-8 ("Searching…"); without this Windows decodes it with its console code page.
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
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
            Assert.Fail("SearchProjectScriptTests needs node on PATH: " + error.Message);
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

            // The output is read with the same bound, so a pipe a child keeps open can't hang the test.
            if (!Task.WaitAll([output, errors], NodeExitTimeout))
            {
                Assert.Fail("the search harness output was not read within " + NodeExitTimeout);
            }

            Assert.True(process.ExitCode == 0, "the search harness failed: " + errors.Result);
            return JsonDocument.Parse(output.Result);
        }
    }
}
