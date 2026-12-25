using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace RoomKit.Tests;

/// <summary><c>/api/search</c> with the factory's own backlog (job 886 AC-1, AC-6, AC-8, AC-9) when it is a file
/// backlog: read from the develop worktree (or the <c>backlog</c> worktree while a factory job runs and it holds
/// edits), named <c>factory</c> after the projects, unreadable when the develop worktree is missing or not on
/// develop. The GitHub case is in <see cref="FactoryGithubBacklogTests"/>. Every test has its own temp root (a git
/// repo with a develop worktree inside it where it needs one) and the sample app with <see cref="FakeJobPy"/>; no
/// real network or port.</summary>
public sealed class SearchFactoryTests : IDisposable
{
    private const string Factory = FactoryBacklog.Name;

    private const string RootBacklog = "- [ ] [#1](backlog/001-root.md) Root only zebra\n";

    private const string DevelopBacklog =
        "- [ ] [#1](backlog/001-dev.md) Develop zebra one\n- [?] [#2](backlog/002-two.md) Develop two\n";

    private const string DevelopStory = "# Develop one\n\nThe quokka story.\n";

    private readonly TempFactoryRoot root = new();

    public SearchFactoryTests()
    {
        root.AddProject("Alpha", "- [ ] [#1](backlog/001-a.md) Alpha zebra\n- [h] Alpha task\n");
    }

    public void Dispose()
    {
        root.Dispose();
    }

    [Fact]
    public async Task FileFactory_IsFoundByTitleStoryAndNumber_AfterTheProjects()
    {
        root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        await using SampleServerFactory factory = Server();
        HttpClient client = await factory.TokenClient();

        using (JsonDocument json = await Search(client, "?q=zebra"))
        {
            JsonElement[] items = Items(json);
            Assert.Equal(["Alpha#1", "factory#1"], items.Select(Key));
            JsonElement item = items[1];
            Assert.Equal("Develop zebra one", item.GetProperty("title").GetString());
            Assert.Equal("title", item.GetProperty("match").GetString());
            Assert.True(item.GetProperty("story").GetBoolean());
            Assert.Equal(["Alpha", Factory], Strings(json.RootElement.GetProperty("projects")));
            Assert.Empty(json.RootElement.GetProperty("unreadable").EnumerateArray());
            Assert.DoesNotContain("Root only", json.RootElement.GetRawText(), StringComparison.Ordinal);
        }

        using (JsonDocument json = await Search(client, "?q=quokka"))
        {
            JsonElement item = Assert.Single(Items(json));
            Assert.Equal("factory#1", Key(item));
            Assert.Equal("story", item.GetProperty("match").GetString());
            Assert.True(item.GetProperty("story").GetBoolean());
        }

        using (JsonDocument json = await Search(client, "?q=" + Uri.EscapeDataString("factory#2")))
        {
            JsonElement item = Assert.Single(Items(json));
            Assert.Equal("factory#2", Key(item));
            Assert.Equal("number", item.GetProperty("match").GetString());
            Assert.Equal("approval", item.GetProperty("mark").GetString());
            // No story file for #2: the link counts, as /api/backlogs and /api/story see it.
            Assert.True(item.GetProperty("story").GetBoolean());
        }

        using (JsonDocument json = await Search(client, "?q=" + Uri.EscapeDataString("#1")))
        {
            Assert.Equal(["Alpha#1", "factory#1"], Items(json).Select(Key));
        }
    }

    [Fact]
    public async Task FileFactory_WhileAFactoryJobRunsWithPendingEdits_IsReadFromTheBacklogWorktree()
    {
        string develop = root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        string pending = Path.Combine(root.Path, ".pending");
        TempFactoryRoot.Git(root.Path, "worktree", "add", "-q", "-b", "backlog", pending, "develop");
        File.WriteAllText(
            Path.Combine(pending, "factory", "backlog.md"),
            "- [ ] [#1](backlog/001-dev.md) Pending edit one\n- [?] [#2](backlog/002-two.md) Develop two\n");
        TempFactoryRoot.Git(pending, "commit", "-q", "-am", "backlog: pending edit");
        string job = Path.Combine(root.Path, "work", "jobs", "1-factory-job");
        Directory.CreateDirectory(job);
        File.WriteAllText(Path.Combine(job, SampleJobFormat.FileName), "stage=make\nproject=factory\ntitle=Factory job\n");
        await using SampleServerFactory factory = Server();
        Assert.True(factory.Services.GetRequiredService<FactoryBacklog>().JobRunning());
        HttpClient client = await factory.TokenClient();

        using (JsonDocument json = await Search(client, "?q=Pending%20edit"))
        {
            JsonElement item = Assert.Single(Items(json));
            Assert.Equal("factory#1", Key(item));
            Assert.Equal("title", item.GetProperty("match").GetString());
        }

        // The story still comes from the backlog worktree (it has the develop story file).
        using (JsonDocument json = await Search(client, "?q=quokka"))
        {
            Assert.Equal("factory#1", Key(Assert.Single(Items(json))));
        }

        using (JsonDocument json = await Search(client, "?q=Develop%20zebra"))
        {
            Assert.Empty(Items(json));
        }

        Assert.Contains(
            "Develop zebra one", File.ReadAllText(Path.Combine(develop, "factory", "backlog.md")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProjectFilter_FactoryAlphaNoneAndUnknown()
    {
        root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        await using SampleServerFactory factory = Server();
        HttpClient client = await factory.TokenClient();

        using (JsonDocument json = await Search(client, "?q=zebra&project=factory"))
        {
            Assert.Equal(["factory#1"], Items(json).Select(Key));
            Assert.Equal(["Alpha", Factory], Strings(json.RootElement.GetProperty("projects")));
        }

        using (JsonDocument json = await Search(client, "?q=zebra&project=Alpha"))
        {
            Assert.Equal(["Alpha#1"], Items(json).Select(Key));
        }

        using (JsonDocument json = await Search(client, "?q=zebra"))
        {
            Assert.Equal(["Alpha#1", "factory#1"], Items(json).Select(Key));
        }

        // A filter alone lists every project's items and the factory's.
        using (JsonDocument json = await Search(client, "?mark=open"))
        {
            Assert.Equal(
                ["Alpha#1", "factory#1"],
                Items(json).Where(item => item.GetProperty("number").ValueKind == JsonValueKind.Number).Select(Key));
        }

        using (JsonDocument json = await Search(client, "?mark=approval&project=factory"))
        {
            Assert.Equal(["factory#2"], Items(json).Select(Key));
        }

        foreach (string bad in new[]
        {
            "?q=zebra&project=Nope", "?q=zebra&project=Factory", "?q=zebra&project=factory&project=Alpha",
        })
        {
            using HttpResponseMessage response = await client.GetAsync(SearchEndpoint.Route + bad);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(SearchEndpoint.InvalidBody, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task NoDevelopWorktree_FactoryIsUnreadable_ProjectsUnchanged()
    {
        await using SampleServerFactory factory = Server();
        HttpClient client = await factory.TokenClient();

        await AssertUnreadable(client);
    }

    [Fact]
    public async Task DevelopWorktreeNotOnDevelop_FactoryIsUnreadable_ProjectsUnchanged()
    {
        string develop = root.AddFactoryDevelop(RootBacklog, DevelopBacklog, "001-dev.md", DevelopStory);
        TempFactoryRoot.Git(develop, "switch", "-q", "-c", "other");
        await using SampleServerFactory factory = Server();
        HttpClient client = await factory.TokenClient();

        await AssertUnreadable(client);
    }

    private static async Task AssertUnreadable(HttpClient client)
    {
        foreach (string query in new[] { "?q=zebra", "?q=zebra&project=Alpha", "?q=zebra&project=factory" })
        {
            using JsonDocument json = await Search(client, query);
            Assert.Equal(query.EndsWith("factory", StringComparison.Ordinal) ? [] : ["Alpha#1"], Items(json).Select(Key));
            Assert.Equal(["Alpha", Factory], Strings(json.RootElement.GetProperty("projects")));
            Assert.Equal([Factory], Strings(json.RootElement.GetProperty("unreadable")));
        }
    }

    /// <summary>The sample app with the factory's develop worktree at <see cref="TempFactoryRoot.FactoryDevelopPath"/>,
    /// inside the test's own temp folder (missing unless the test made it).</summary>
    private SampleServerFactory Server()
    {
        return new SampleServerFactory(
            root.Path,
            addServices: services => services.Services.AddSingleton(new FactoryBacklog(root.Path, root.FactoryDevelopPath)));
    }

    internal static async Task<JsonDocument> Search(HttpClient client, string query)
    {
        using HttpResponseMessage response = await client.GetAsync(SearchEndpoint.Route + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    internal static JsonElement[] Items(JsonDocument json)
    {
        return [.. json.RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone())];
    }

    /// <summary><c>project#number</c> of a found item.</summary>
    internal static string Key(JsonElement item)
    {
        return item.GetProperty("project").GetString() + "#" + item.GetProperty("number");
    }

    internal static string[] Strings(JsonElement array)
    {
        return [.. array.EnumerateArray().Select(item => item.GetString()!)];
    }
}
