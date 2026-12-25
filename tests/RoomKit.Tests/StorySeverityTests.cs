using System.Net;
using System.Text.Json;

namespace RoomKit.Tests;

/// <summary>A security story's <c>Severity:</c> line (<see cref="StorySeverity"/>), read with job.py's rule, and the
/// <c>severity</c> it gives in <c>/api/backlogs</c> rows and <c>/api/story</c> for a file backlog. Each test has its
/// own temp root.</summary>
public sealed class StorySeverityTests : IDisposable
{
    private readonly TempFactoryRoot root = new();

    public void Dispose()
    {
        root.Dispose();
    }

    [Theory]
    [InlineData("# T\n\nCategory: security\nSeverity: low\n\n## What\n", "low")]
    [InlineData("# T\n\nCategory: security\nSeverity: medium\n\n## What\n", "medium")]
    [InlineData("# T\n\nCategory: security\nSeverity: high\n\n## What\n", "high")]
    [InlineData("# T\n\nCategory: security\nSeverity: critical\n\n## What\n", "critical")]
    [InlineData("# T\n\nCategory: security\n\n## What\n", null)]
    [InlineData("# T\n\nCategory: security\nSeverity: severe\n\n## What\n", null)]
    [InlineData("# T\n\nCategory: security\nSeverity: High\n\n## What\n", null)]
    [InlineData("# T\n\nCategory: bug\nSeverity: high\n\n## What\n", null)]
    [InlineData("# T\n\nSeverity: high\n\n## What\n", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Parse_GivesTheLevelOfASecurityStoryOnly(string? text, string? expected)
    {
        Assert.Equal(expected, StorySeverity.Parse(text));
    }

    [Theory]
    [InlineData("# T\n\nSeverity: high\nCategory: security\n\n## What\n", "high")]
    [InlineData("# T\n\nCategory: security\n\nSome words.\n\nSeverity: medium\n## What\n", "medium")]
    [InlineData("# T\n\nCategory: security\nSeverity:high\n", "high")]
    [InlineData("# T\n\nCategory: security\nSeverity: high \n", "high")]
    [InlineData("# T\r\n\r\nCategory: security\r\nSeverity: critical\r\n\r\n## What\r\n", "critical")]
    [InlineData("# T\n\nCategory: security\nSeverity:\thigh\t\n", "high")]
    [InlineData("# T\n\nCategory: security\n\n## What\nSeverity: high\n", null)]
    [InlineData("# T\n\nCategory: security\n## Severity\nSeverity: high\n", null)]
    [InlineData("# T\n\nCategory: security\nseverity: high\n", null)]
    [InlineData("# T\n\nCategory: security\nSEVERITY: high\n", null)]
    [InlineData("# T\n\nCategory: security\n Severity: high\n", null)]
    [InlineData("# T\n\nCategory: security\nSeverity: high now\n", null)]
    [InlineData("# T\n\nCategory: security\nSeverity:\n", null)]
    [InlineData("# T\n\nCategory: security\nSeverity: low\nSeverity: high\n", "low")]
    [InlineData("# T\n\nCategory: security\nSeverity: bad\nSeverity: high\n", null)]
    public void Parse_CountsOnlyTheFirstLineBeforeTheFirstHeading(string text, string? expected)
    {
        Assert.Equal(expected, StorySeverity.Parse(text));
    }

    [Theory]
    [InlineData("low", true)]
    [InlineData("medium", true)]
    [InlineData("high", true)]
    [InlineData("critical", true)]
    [InlineData("High", false)]
    [InlineData(" high", false)]
    [InlineData("severe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsLevel_IsExactlyOneOfTheFourLevels(string? level, bool expected)
    {
        Assert.Equal(expected, StorySeverity.IsLevel(level));
        Assert.Equal(["low", "medium", "high", "critical"], StorySeverity.Levels);
    }

    [Fact]
    public async Task FileBacklog_RowsAndStoryGiveTheSeverityOfASecurityItemOnly()
    {
        string alpha = root.AddProject(
            "Alpha",
            "- [ ] [#1](backlog/001-a.md) Leak\n- [ ] [#2](backlog/002-b.md) Look\n"
            + "- [ ] [#3](backlog/003-c.md) Unrated\n- [h] A task\n");
        TempFactoryRoot.AddStory(alpha, "001-a.md", "# Leak\n\nCategory: security\nSeverity: critical\n\n## What\n");
        TempFactoryRoot.AddStory(alpha, "002-b.md", "# Look\n\nCategory: ux\nSeverity: high\n\n## What\n");
        TempFactoryRoot.AddStory(alpha, "003-c.md", "# Unrated\n\nCategory: security\n\n## What\n");
        await using SampleServerFactory factory = new(root.Path);
        HttpClient client = await factory.TokenClient();

        using JsonDocument backlogs = JsonDocument.Parse(await client.GetStringAsync("/api/backlogs"));
        JsonElement project = backlogs.RootElement.GetProperty("projects").EnumerateArray()
            .Single(entry => entry.GetProperty("name").GetString() == "Alpha");
        JsonElement[] open = [.. project.GetProperty("open").EnumerateArray()];

        Assert.Equal(["1:critical", "2:", "3:"], open.Select(row => row.GetProperty("number").GetInt32() + ":"
            + row.GetProperty("severity").GetString()));
        Assert.All(open.Skip(1), row => Assert.Equal(JsonValueKind.Null, row.GetProperty("severity").ValueKind));
        Assert.Equal("security", open[0].GetProperty("category").GetString());
        Assert.Equal(JsonValueKind.Null, project.GetProperty("user")[0].GetProperty("severity").ValueKind);
        Assert.Equal("critical", await StorySeverityOf(client, "1"));
        Assert.Null(await StorySeverityOf(client, "2"));
        Assert.Null(await StorySeverityOf(client, "3"));
    }

    private static async Task<string?> StorySeverityOf(HttpClient client, string number)
    {
        using HttpResponseMessage response = await client.GetAsync("/api/story?project=Alpha&number=" + number);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement severity = json.RootElement.GetProperty("severity");
        return severity.ValueKind == JsonValueKind.Null ? null : severity.GetString();
    }
}
