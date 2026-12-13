using System.Net;
using System.Text;
using System.Text.Json;

namespace RoomKit.Tests;

/// <summary><c>POST /api/backlog/change</c> with <c>action: "add"</c> on a file backlog: a temp project repo on
/// <c>develop</c> without a remote. A <c>category</c> gives the story its <c>Category:</c> line where
/// <see cref="StoryCategory.Set"/> places it; without one the story is as before; <c>security</c> and unknown names are
/// <c>400 invalid</c>. Each test has its own <see cref="TempFactoryRoot"/>, deleted on dispose.</summary>
public sealed class BacklogAddTests : IDisposable
{
    private const string Project = "Alpha";

    private readonly TempFactoryRoot root = new();

    public void Dispose()
    {
        root.Dispose();
    }

    [Fact]
    public async Task Add_WithoutACategory_WritesTheStoryAsBefore()
    {
        string folder = Setup();

        (HttpStatusCode status, _) = await Post(null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(
            Encoding.UTF8.GetBytes("# 002 New item\n\n## What\n\nThe what.\n\n## Why\n\nThe why.\n"),
            File.ReadAllBytes(Path.Combine(folder, "backlog", "002-new-item.md")));
    }

    [Theory]
    [InlineData("ui")]
    [InlineData("tidy-up")]
    public async Task Add_WithACategory_WritesTheCategoryLineBeforeWhat(string category)
    {
        string folder = Setup();

        (HttpStatusCode status, _) = await Post(category);

        Assert.Equal(HttpStatusCode.OK, status);
        byte[] story = File.ReadAllBytes(Path.Combine(folder, "backlog", "002-new-item.md"));
        Assert.Equal(
            Encoding.UTF8.GetBytes(
                "# 002 New item\n\nCategory: " + category + "\n\n## What\n\nThe what.\n\n## Why\n\nThe why.\n"),
            story);
        Assert.Equal(category, StoryCategory.Parse(Encoding.UTF8.GetString(story)));
        Assert.Contains("[#2](backlog/002-new-item.md) New item", File.ReadAllText(Path.Combine(folder, "backlog.md")),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("security")]
    [InlineData("Bug")]
    [InlineData("other")]
    public async Task Add_WithSecurityOrAnUnknownCategory_IsInvalidAndWritesNothing(string category)
    {
        string folder = Setup();
        string head = TempFactoryRoot.Git(folder, "rev-parse", "HEAD");

        (HttpStatusCode status, JsonElement answer) = await Post(category);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid", answer.GetProperty("error").GetString());
        Assert.Equal(head, TempFactoryRoot.Git(folder, "rev-parse", "HEAD"));
        Assert.False(File.Exists(Path.Combine(folder, "backlog", "002-new-item.md")));
    }

    /// <summary>Creates <c>Alpha</c> with one item and its story, as a git repo on <c>develop</c> without a
    /// remote.</summary>
    private string Setup()
    {
        string folder = root.AddProject(Project, "# Backlog\n\n- [ ] [#1](backlog/001-one.md) One\n");
        TempFactoryRoot.AddStory(folder, "001-one.md", "# 001 One\n\n## What\n\nx\n\n## Why\n\ny\n");
        TempFactoryRoot.InitGit(folder, ProjectGit.Branch);
        return folder;
    }

    /// <summary>Reads the version from <c>GET /api/backlogs</c>, posts one add at the bottom (with
    /// <paramref name="category"/> when not <c>null</c>) and returns the status and JSON answer.</summary>
    private async Task<(HttpStatusCode Status, JsonElement Answer)> Post(string? category)
    {
        await using SampleServerFactory factory = new(root.Path);
        HttpClient client = await factory.TokenClient();
        using HttpResponseMessage listed = await client.GetAsync("/api/backlogs");
        using JsonDocument backlogs = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        string version = backlogs.RootElement.GetProperty("projects").EnumerateArray()
            .Single(project => project.GetProperty("name").GetString() == Project)
            .GetProperty("version").GetString()!;

        Dictionary<string, object> fields = new()
        {
            ["project"] = Project,
            ["version"] = version,
            ["action"] = "add",
            ["where"] = "bottom",
            ["title"] = "New item",
            ["what"] = "The what.",
            ["why"] = "The why.",
        };
        if (category is not null)
        {
            fields["category"] = category;
        }

        using HttpResponseMessage response = await client.PostAsync(
            BacklogChangeEndpoint.Route, PushTestData.Json(JsonSerializer.Serialize(fields)));
        using JsonDocument answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, answer.RootElement.Clone());
    }
}
