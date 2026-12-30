using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace RoomKit.Tests;

/// <summary>Approve, Done and Drop in the bar of an opened story in <c>edit.js</c> (<c>showStoryDecision</c>): which
/// buttons a <c>[h]</c>, <c>[?]</c>, <c>[ ]</c> and <c>[x]</c> item gets, the confirm text of each Drop, the request it
/// sends, and what a refresh, a mark change and an open form do to the buttons. Runs
/// <c>Shared/StoryDropHarness.js</c> with <c>node</c>: it loads the real <c>edit.js</c> into a <c>node:vm</c> context
/// with a stub story bar, a scripted <c>confirm</c> and a faked <c>authFetch</c>, and waits on the promise each step
/// starts, never on a timer. The harness is copied into this test's own temp folder (deleted on dispose) and node must
/// exit within <see cref="NodeExitTimeout"/>.</summary>
public sealed class StoryDropScriptTests : IDisposable
{
    private const string UserText = "Drop this task? It is removed from the backlog and not marked as done.";
    private const string ProposedText = "Drop this proposal? Its line and story file are removed in one commit.";
    private const string ChangedText = "Backlog changed since you loaded it. Reload and try again.";

    private static readonly TimeSpan NodeExitTimeout = TimeSpan.FromSeconds(60);

    private readonly string folder =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "roomkit-story-drop-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void Bar_ShowsDropDirectlyAfterDoneOnAUserItem_AndNoDropOnApprovedOrDone()
    {
        using JsonDocument result = Run();
        JsonElement bars = result.RootElement.GetProperty("bars");

        Assert.Equal(["Done", "Drop"], Texts(bars.GetProperty("user")));
        Assert.Equal(["Approve", "Drop"], Texts(bars.GetProperty("proposed")));
        Assert.Empty(Texts(bars.GetProperty("approved")));
        Assert.Empty(Texts(bars.GetProperty("done")));

        JsonElement drop = bars.GetProperty("user")[1];
        Assert.Equal("Drop #7", drop.GetProperty("label").GetString());
        Assert.Contains("edit-danger", drop.GetProperty("className").GetString()!.Split(' '));
        Assert.False(drop.GetProperty("hidden").GetBoolean());
    }

    [Theory]
    [InlineData("userNo", UserText)]
    [InlineData("proposedNo", ProposedText)]
    public void Drop_Cancelled_SendsNothing(string name, string text)
    {
        using JsonDocument result = Run();
        JsonElement click = result.RootElement.GetProperty(name);

        Assert.Equal([text], Strings(click.GetProperty("confirms")));
        Assert.Empty(click.GetProperty("changes").EnumerateArray());
        Assert.Empty(click.GetProperty("calls").EnumerateArray());
    }

    [Theory]
    [InlineData("userYes", UserText, "drop", new[] { "back" })]
    [InlineData("userYesDirect", UserText, "drop", new[] { "replaceState #backlogs", "route" })]
    [InlineData("userDone", null, "done", new[] { "back" })]
    [InlineData("proposedYes", ProposedText, "drop", new[] { "back" })]
    [InlineData("proposedApprove", null, "approve", new[] { "back" })]
    public void Button_SendsOneChangeWithTheLineLookedUpAtTheTap_AndClosesTheStory(
        string name, string? text, string action, string[] calls)
    {
        using JsonDocument result = Run();
        JsonElement click = result.RootElement.GetProperty(name);

        Assert.Equal(text is null ? [] : new[] { text }, Strings(click.GetProperty("confirms")));
        JsonElement change = Assert.Single(click.GetProperty("changes").EnumerateArray());
        Assert.Equal(
            ["project", "version", "line", "action"], change.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal("Alpha", change.GetProperty("project").GetString());
        Assert.Equal("v2", change.GetProperty("version").GetString());
        Assert.Equal(9, change.GetProperty("line").GetInt32());
        Assert.Equal(action, change.GetProperty("action").GetString());
        Assert.Equal(calls, Strings(click.GetProperty("calls")));
        Assert.Equal("Saved.", click.GetProperty("notice").GetString());
    }

    [Fact]
    public void Drop_Refused_StaysOnTheStoryWithItsNotice()
    {
        using JsonDocument result = Run();
        JsonElement click = result.RootElement.GetProperty("userWaited");

        Assert.Single(click.GetProperty("changes").EnumerateArray());
        Assert.Empty(click.GetProperty("calls").EnumerateArray());
        Assert.StartsWith("Item #5 waits for this one", click.GetProperty("notice").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("changedToProposed")]
    [InlineData("changedToApproved")]
    [InlineData("changedToDone")]
    [InlineData("proposedChangedToUser")]
    public void Drop_OfAnItemWhoseMarkChanged_SendsNothingAndReloadsTheStory(string name)
    {
        using JsonDocument result = Run();
        JsonElement click = result.RootElement.GetProperty(name);

        Assert.Single(click.GetProperty("confirms").EnumerateArray());
        Assert.Empty(click.GetProperty("changes").EnumerateArray());
        Assert.Equal(["loadStory Alpha"], Strings(click.GetProperty("calls")));
        Assert.Equal(ChangedText, click.GetProperty("notice").GetString());
    }

    [Fact]
    public void Refresh_KeepsTheButtonsOfAUserItem_AndReplacesThemWhenTheMarkChanged()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.True(root.GetProperty("sameButtons").GetBoolean());
        Assert.True(root.GetProperty("focusKept").GetBoolean());
        Assert.Equal(["Approve", "Drop"], Texts(root.GetProperty("userToProposed")));
        Assert.Equal([ProposedText], Strings(root.GetProperty("userToProposedDrop").GetProperty("confirms")));
        Assert.Equal(["Done", "Drop"], Texts(root.GetProperty("proposedToUser")));
        Assert.Equal([UserText], Strings(root.GetProperty("proposedToUserDrop").GetProperty("confirms")));
        Assert.Empty(Texts(root.GetProperty("userToDone")));
    }

    [Theory]
    [InlineData("editStory")]
    [InlineData("addNote")]
    public void OpenForm_HidesDoneAndDrop_UntilItIsClosed(string name)
    {
        using JsonDocument result = Run();
        JsonElement form = result.RootElement.GetProperty(name);

        Assert.True(form.GetProperty("formOpen").GetBoolean());
        foreach ((string step, bool hidden) in new[] { ("kept", true), ("rebuilt", true), ("closed", false) })
        {
            JsonElement buttons = form.GetProperty(step);
            Assert.Equal(["Done", "Drop"], Texts(buttons));
            Assert.All(buttons.EnumerateArray(), button => Assert.Equal(hidden, button.GetProperty("hidden").GetBoolean()));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string[] Texts(JsonElement buttons)
    {
        return [.. buttons.EnumerateArray().Select(button => button.GetProperty("text").GetString() ?? "")];
    }

    private static string[] Strings(JsonElement array)
    {
        return [.. array.EnumerateArray().Select(item => item.GetString() ?? "")];
    }

    /// <summary>Copies the harness into the temp folder, writes the scenario next to it, runs node and returns the
    /// JSON it printed; fails the test when node is missing, does not exit in time or fails.</summary>
    private JsonDocument Run()
    {
        string harness = Path.Combine(folder, "StoryDropHarness.js");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Shared", "StoryDropHarness.js"), harness);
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
            Assert.Fail("StoryDropScriptTests needs node on PATH: " + error.Message);
            throw;
        }

        using (process)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(NodeExitTimeout))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("the story drop harness did not exit within " + NodeExitTimeout);
            }

            process.WaitForExit();
            Assert.True(process.ExitCode == 0, "the story drop harness failed: " + errors.Result);
            return JsonDocument.Parse(output.Result);
        }
    }
}
