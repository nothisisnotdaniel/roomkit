using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace RoomKit.Tests;

/// <summary>The edit row of a backlog line in <c>edit.js</c> (<c>editRow</c>): which buttons a <c>[?]</c>, <c>[ ]</c>,
/// <c>[h]</c> and <c>[x]</c> line gets, the confirm text of Drop, the request it sends and the notice of a <c>409
/// waited_on</c> answer (AC-8, AC-9), which names the waiting items when the answer has valid numbers (job 588 AC-4 to
/// AC-6), and a GitHub backlog refusal's notice: the fixed text and the answer's <c>message</c> (job 620 AC-6), and the
/// Add form's Category select and the request it sends (job 667 AC-9). Runs <c>Shared/EditRowHarness.js</c> with
/// <c>node</c>: it loads the real <c>edit.js</c> into a <c>node:vm</c> context with stub globals, a scripted
/// <c>confirm</c> and a faked <c>authFetch</c>, and waits on the promise each click starts, never on a timer. The
/// harness is copied into this test's own temp folder (deleted on dispose) and node must exit within <see
/// cref="NodeExitTimeout"/>.</summary>
public sealed class EditRowScriptTests : IDisposable
{
    private static readonly TimeSpan NodeExitTimeout = TimeSpan.FromSeconds(60);

    private readonly string folder =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "roomkit-edit-row-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void EditRow_ShowsDropOnProposedApprovedAndUserLines_ApproveOnlyOnProposed()
    {
        using JsonDocument result = Run();
        JsonElement rows = result.RootElement.GetProperty("rows");

        Assert.Equal(["Approve", "Drop", "To top", "Edit title"], Texts(rows.GetProperty("proposed")));
        Assert.Equal(["Drop", "To top", "Edit title"], Texts(rows.GetProperty("approved")));
        Assert.Equal(["Drop", "To top", "Edit title"], Texts(rows.GetProperty("user")));
        Assert.Equal(JsonValueKind.Null, rows.GetProperty("done").ValueKind);

        foreach (string name in new[] { "approved", "user" })
        {
            JsonElement drop = rows.GetProperty(name).EnumerateArray().First();
            Assert.Equal("Drop #7", drop.GetProperty("label").GetString());
            Assert.Contains("edit-danger", drop.GetProperty("className").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Drop_ConfirmsWithItsOwnText_AndSendsOnlyWhenConfirmed()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;
        JsonElement texts = root.GetProperty("texts");
        Assert.Equal(
            "Drop this approved item? Its line and story file are removed in one commit.",
            texts.GetProperty("confirmDropApproved").GetString());
        string approved = texts.GetProperty("confirmDropApproved").GetString()!;
        string proposed = texts.GetProperty("confirmDrop").GetString()!;
        Assert.Equal("Drop this proposal? Its line and story file are removed in one commit.", proposed);
        const string User = "Drop this task? It is removed from the backlog and not marked as done.";

        foreach ((string name, string text, bool sent) in new[]
        {
            ("approvedNo", approved, false), ("proposedNo", proposed, false), ("userNo", User, false),
            ("proposedYes", proposed, true), ("approvedYes", approved, true), ("userYes", User, true),
        })
        {
            JsonElement click = root.GetProperty(name);
            Assert.Equal([text], Strings(click.GetProperty("confirms")));
            JsonElement[] requests = [.. click.GetProperty("requests").EnumerateArray()];
            Assert.Equal(sent ? 1 : 0, requests.Length);
            if (sent)
            {
                Assert.Equal("/api/backlog/change", requests[0].GetProperty("url").GetString());
                Assert.Equal("POST", requests[0].GetProperty("method").GetString());
                JsonElement body = requests[0].GetProperty("body");
                Assert.Equal("drop", body.GetProperty("action").GetString());
                Assert.Equal("Alpha", body.GetProperty("project").GetString());
                Assert.Equal("v1", body.GetProperty("version").GetString());
                Assert.Equal(4, body.GetProperty("line").GetInt32());
            }
        }
    }

    [Fact]
    public void WaitedOnAnswer_ShowsTheFixedText_NotTheServerText()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;
        string expected = "Another item waits for this one (after:). Change or drop that item first. Nothing was changed.";

        Assert.Equal(expected, root.GetProperty("texts").GetProperty("waitedOn").GetString());
        Assert.Equal("Saved.", root.GetProperty("proposedYes").GetProperty("notice").GetString());
        Assert.Equal(expected, root.GetProperty("approvedYes").GetProperty("notice").GetString());
        Assert.True(root.GetProperty("noticeError").GetBoolean());
    }

    [Theory]
    [InlineData("waitedOne", "Item #5 waits for this one (after:). Change or drop #5 first. Nothing was changed.")]
    [InlineData("waitedTwo", "Items #5, #7 wait for this one (after:). Change or drop them first. Nothing was changed.")]
    public void WaitedOnAnswer_NamesTheWaitingItems(string name, string expected)
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(expected, root.GetProperty(name).GetProperty("notice").GetString());
        Assert.True(root.GetProperty("waitedOneError").GetBoolean());
    }

    [Theory]
    [InlineData("waitedEmpty")]
    [InlineData("waitedInvalid")]
    [InlineData("waitedNotArray")]
    public void WaitedOnAnswer_WithoutAValidNumber_ShowsTheFixedText(string name)
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(
            root.GetProperty("texts").GetProperty("waitedOn").GetString(),
            root.GetProperty(name).GetProperty("notice").GetString());
    }

    [Theory]
    [InlineData("refusedMessage", "refused", " error: item #7 is claimed")]
    [InlineData("refusedNoMessage", "refused", "")]
    [InlineData("unknownMessage", "failed", " boom")]
    [InlineData("messageNotString", "refused", "")]
    public void GithubRefusal_ShowsTheFixedTextAndTheMessage(string name, string code, string message)
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(
            root.GetProperty("texts").GetProperty(code).GetString() + message,
            root.GetProperty(name).GetProperty("notice").GetString());
        Assert.True(root.GetProperty("refusedMessageError").GetBoolean());
    }

    [Fact]
    public void GithubRefusal_MessageIsCappedAt300()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(
            root.GetProperty("texts").GetProperty("githubFailed").GetString() + " " + new string('x', 300),
            root.GetProperty("githubFailedMessage").GetProperty("notice").GetString());
    }

    [Fact]
    public void AddForm_HasACategorySelect_NoCategoryChosenFirst_WithoutSecurity()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        Assert.Equal(["Title", "What", "Why", "Category", "Where"], Strings(root.GetProperty("addLabels")));
        JsonElement[] options = [.. root.GetProperty("addCategories").EnumerateArray()];
        Assert.Equal(
            ["No category", "feature", "bug", "ux", "ui", "tidy-up", "test", "ci", "docs"],
            options.Select(option => option.GetProperty("text").GetString()!).ToArray());
        Assert.Equal(
            ["", "feature", "bug", "ux", "ui", "tidy-up", "test", "ci", "docs"],
            options.Select(option => option.GetProperty("value").GetString()!).ToArray());
        Assert.Equal([true, false, false, false, false, false, false, false, false],
            options.Select(option => option.GetProperty("selected").GetBoolean()).ToArray());
    }

    [Fact]
    public void AddForm_SendsTheCategoryOnlyWhenOneIsChosen()
    {
        using JsonDocument result = Run();
        JsonElement root = result.RootElement;

        JsonElement without = root.GetProperty("addWithout").EnumerateArray().Single();
        Assert.Equal("add", without.GetProperty("action").GetString());
        Assert.Equal("New", without.GetProperty("title").GetString());
        Assert.Equal("top", without.GetProperty("where").GetString());
        Assert.False(without.TryGetProperty("category", out _));

        JsonElement with = root.GetProperty("addWith").EnumerateArray().Single();
        Assert.Equal("add", with.GetProperty("action").GetString());
        Assert.Equal("bug", with.GetProperty("category").GetString());
        Assert.Equal(
            ["project", "version", "action", "where", "title", "what", "why", "category"],
            with.EnumerateObject().Select(property => property.Name).ToArray());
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
        string harness = Path.Combine(folder, "EditRowHarness.js");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Shared", "EditRowHarness.js"), harness);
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
            Assert.Fail("EditRowScriptTests needs node on PATH: " + error.Message);
            throw;
        }

        using (process)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(NodeExitTimeout))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("the edit row harness did not exit within " + NodeExitTimeout);
            }

            process.WaitForExit();
            Assert.True(process.ExitCode == 0, "the edit row harness failed: " + errors.Result);
            return JsonDocument.Parse(output.Result);
        }
    }
}
