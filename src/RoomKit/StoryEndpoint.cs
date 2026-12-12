using System.Text.RegularExpressions;
using Microsoft.Extensions.Primitives;

namespace RoomKit;

/// <summary>The <c>GET /api/story</c> response: the block tree, plus the raw <c>Markdown</c> and its
/// <c>StoryVersion</c> (SHA-256 of the file bytes) for the story editor, and its <c>Category</c>
/// (<see cref="StoryCategory"/>, <c>null</c> without one).</summary>
internal sealed record StoryResponse(
    string Project,
    int Number,
    string Title,
    IReadOnlyList<StoryBlock> Blocks,
    string Markdown,
    string StoryVersion,
    string? Category);

/// <summary><c>GET /api/story?project=&lt;name&gt;&amp;number=&lt;N&gt;</c>: one numbered backlog item's story as a
/// block tree. Only <c>project</c> (matched exactly against the discovered projects) and <c>number</c> are read;
/// the file path comes from the backlog line. Every refusal is the same fixed 404, except a project whose backlog is
/// on GitHub (<see cref="GithubBacklogRows"/>): its items have no story file, so it gets
/// <see cref="GithubBody"/> (404, <c>reason: "github_backlog"</c>) without reading any file.</summary>
internal static partial class StoryEndpoint
{
    public const string Route = "/api/story";

    public const string NotFoundBody = "{\"error\":\"not found\"}";

    /// <summary>The 404 body for a project whose backlog is on GitHub.</summary>
    public const string GithubBody = "{\"error\":\"not found\",\"reason\":\"github_backlog\"}";

    public static void Map(WebApplication app)
    {
        app.MapMethods(Route, [HttpMethods.Get, HttpMethods.Head], async (
            FactoryRoot root, BacklogWorktree worktree, FactoryBacklog factory, GithubBacklogWatcher github,
            HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            StringValues projectValue = context.Request.Query["project"];
            if (projectValue.Count == 1 && github.Snapshot().IsGithub(projectValue[0] ?? ""))
            {
                return Results.Content(GithubBody, "application/json", statusCode: StatusCodes.Status404NotFound);
            }

            StoryResponse? story = await Build(
                root.Path, worktree, context.Request.Query["project"], context.Request.Query["number"], factory);
            if (story is null)
            {
                return Results.Content(NotFoundBody, "application/json", statusCode: StatusCodes.Status404NotFound);
            }

            return Results.Json(story);
        });
    }

    /// <summary>The story, read from the project's backlog source folder (<see cref="BacklogSource"/>; for
    /// <c>factory</c> its <see cref="BacklogSource.ForFactory"/> folder), or <c>null</c>.</summary>
    public static async Task<StoryResponse?> Build(
        string factoryRoot,
        BacklogWorktree worktree,
        StringValues projectValue,
        StringValues numberValue,
        FactoryBacklog? factory = null)
    {
        if (projectValue.Count != 1 || numberValue.Count != 1)
        {
            return null;
        }

        string projectName = projectValue[0] ?? "";
        string numberText = numberValue[0] ?? "";
        if (!Number().IsMatch(numberText) || !BacklogParser.TryParseNumber(numberText, out int number))
        {
            return null;
        }

        ProjectFolder? project;
        if (factory is not null && string.Equals(projectName, FactoryBacklog.Name, StringComparison.Ordinal))
        {
            project = (await BacklogSource.ForFactory(factory, worktree)).Source;
        }
        else
        {
            ProjectFolder? found = ProjectFinder.Find(factoryRoot)
                .FirstOrDefault(folder => string.Equals(folder.Name, projectName, StringComparison.Ordinal));
            project = found is null ? null : await BacklogSource.For(found, worktree);
        }

        if (project is null)
        {
            return null;
        }

        Backlog? backlog = BacklogReader.Read(project);
        BacklogEntry? entry = backlog?.All.FirstOrDefault(line => line.Number == number);
        if (entry is null)
        {
            return null;
        }

        byte[]? bytes = StoryReader.ReadBytes(project, entry);
        if (bytes is null)
        {
            return null;
        }

        string text = SafeFileReader.Decode(bytes);
        return new StoryResponse(
            project.Name, number, entry.Title, StoryMarkdown.Parse(text), text, SafeFileReader.Version(bytes),
            StoryCategory.Parse(text));
    }

    [GeneratedRegex(@"\A[0-9]{1,9}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
