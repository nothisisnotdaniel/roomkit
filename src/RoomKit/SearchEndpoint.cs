using System.Text.RegularExpressions;
using Microsoft.Extensions.Primitives;

namespace RoomKit;

/// <summary>One item in the <c>GET /api/search</c> response. <c>Mark</c> is <c>open</c>, <c>approval</c>,
/// <c>task</c> or <c>done</c>; <c>Story</c> says whether the line links a numbered story; <c>Match</c> says how the
/// item was found: <c>number</c>, <c>title</c>, <c>story</c> or <c>filter</c>; <c>Category</c> is the story's
/// category (<see cref="StoryCategory"/>) or <c>null</c>. No story text, path or version.</summary>
internal sealed record SearchItem(
    string Project, int? Number, string Mark, string Title, string Rest, bool Story, string Match, string? Category);

/// <summary>The <c>GET /api/search</c> response: at most <see cref="SearchEndpoint.MaxItems"/> items, the full
/// count, every discovered project name and the names of the projects whose <c>backlog.md</c> can't be read.</summary>
internal sealed record SearchResponse(
    IReadOnlyList<SearchItem> Items, int Total, IReadOnlyList<string> Projects, IReadOnlyList<string> Unreadable);

/// <summary>The checked request: the trimmed query, and the mark, project and category filters (<c>null</c> when not
/// set).</summary>
internal sealed record SearchQuery(string Text, string? Mark, string? Project, string? Category = null);

/// <summary><c>GET /api/search?q=&amp;mark=&amp;project=&amp;category=</c>: finds backlog items across every discovered project by
/// number (<c>#N</c>, <c>Name#N</c>), by words in the title or rest, or else by words in the story (read only
/// through <see cref="StoryReader.Read"/>, and only for an item that passes the filters and did not match on its
/// title, or for its category: at most once per item). A GitHub backlog comes from the
/// <see cref="GithubBacklogWatcher"/>'s memory, and so does each item's story text (the text <c>/api/story</c>
/// serves): it feeds the story match, the category when the JSON has none, and <c>Story</c>, which is true only for
/// a number that is there once and has a story text. Read-only; <c>q</c> is only compared as text, never used as a
/// path, pattern or log value.</summary>
internal static partial class SearchEndpoint
{
    public const string Route = "/api/search";

    public const int MaxItems = 100;

    public const int MaxQueryLength = 200;

    public const string InvalidBody = "{\"error\":\"invalid\"}";

    private const string MatchNumber = "number";
    private const string MatchTitle = "title";
    private const string MatchStory = "story";
    private const string MatchFilter = "filter";

    private static readonly Dictionary<string, string> MarkNames = new(StringComparer.Ordinal)
    {
        [" "] = "open",
        ["?"] = "approval",
        ["h"] = "task",
        ["x"] = "done",
    };

    private static readonly HashSet<string> Marks = new(MarkNames.Values, StringComparer.Ordinal);

    public static void Map(WebApplication app)
    {
        app.MapMethods(Route, [HttpMethods.Get, HttpMethods.Head], async (
            FactoryRoot root, BacklogWorktree worktree, GithubBacklogWatcher github, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            IReadOnlyList<ProjectFolder> projects = ProjectFinder.Find(root.Path);
            GithubBacklogs githubBacklogs = github.Snapshot();
            SearchQuery? query = Check(context.Request.Query, projects);
            if (query is null)
            {
                return Results.Content(InvalidBody, "application/json", statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Json(Build(await BacklogSource.ForAll(projects, worktree, githubBacklogs), query, githubBacklogs));
        });
    }

    /// <summary>The checked query, or <c>null</c> for a repeated parameter, an unknown mark or category, a project
    /// that is not a discovered name or a <c>q</c> over <see cref="MaxQueryLength"/> characters. An empty
    /// <c>mark</c>, <c>project</c> or <c>category</c> means no filter.</summary>
    public static SearchQuery? Check(IQueryCollection query, IReadOnlyList<ProjectFolder> projects)
    {
        foreach (KeyValuePair<string, StringValues> pair in query)
        {
            if (pair.Value.Count != 1)
            {
                return null;
            }
        }

        string text = query.TryGetValue("q", out StringValues q) ? q[0] ?? "" : "";
        if (text.Length > MaxQueryLength)
        {
            return null;
        }

        string? mark = Optional(query, "mark");
        if (mark is not null && !Marks.Contains(mark))
        {
            return null;
        }

        string? project = Optional(query, "project");
        if (project is not null
            && !projects.Any(folder => string.Equals(folder.Name, project, StringComparison.Ordinal)))
        {
            return null;
        }

        string? category = Optional(query, "category");
        if (category is not null && !StoryCategory.IsName(category))
        {
            return null;
        }

        return new SearchQuery(text.Trim(), mark, project, category);
    }

    public static SearchResponse Build(IReadOnlyList<ProjectFolder> projects, SearchQuery query, GithubBacklogs? github = null)
    {
        GithubBacklogs backlogs = github ?? GithubBacklogs.None;
        List<string> unreadable = [];
        List<(SearchItem Item, StoryText Story)> numbers = [];
        List<(SearchItem Item, StoryText Story)> titles = [];
        List<(SearchItem Item, StoryText Story)> stories = [];
        List<(SearchItem Item, StoryText Story)> filtered = [];

        bool hasFilter = query.Mark is not null || query.Project is not null || query.Category is not null;
        bool empty = query.Text.Length == 0;
        NumberQuery? number = empty ? null : ParseNumber(query.Text);
        // A repeated word (ignoring case) changes no result, so it is scanned only once.
        string[] words = empty || number is not null
            ? []
            : query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        foreach (ProjectFolder project in projects)
        {
            BacklogFile? file = backlogs.Read(project);
            if (file is null)
            {
                unreadable.Add(project.Name);
                continue;
            }

            bool fromJson = backlogs.IsGithub(project.Name);
            GithubStories githubStories = fromJson ? backlogs.State(project.Name).Stories : GithubStories.None;
            HashSet<int> repeated = fromJson ? Repeated(file.Backlog) : [];
            if ((empty && !hasFilter)
                || (query.Project is not null && !string.Equals(project.Name, query.Project, StringComparison.Ordinal))
                || (number?.Project is not null
                    && !string.Equals(project.Name, number.Project, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            foreach (BacklogEntry entry in file.Backlog.All.OrderBy(line => line.Line))
            {
                string mark = MarkNames[entry.Mark];
                if (query.Mark is not null && !string.Equals(mark, query.Mark, StringComparison.Ordinal))
                {
                    continue;
                }

                // The story is read at most once per item, and only when needed: for the category filter, the story
                // match or a returned item's category.
                StoryText story = new(project, entry, fromJson ? githubStories : null);
                if (query.Category is not null && !string.Equals(story.Category, query.Category, StringComparison.Ordinal))
                {
                    continue;
                }

                if (empty)
                {
                    filtered.Add((ToItem(project, entry, mark, MatchFilter, story.Linked(repeated)), story));
                }
                else if (number is not null)
                {
                    if (entry.Number == number.Number)
                    {
                        numbers.Add((ToItem(project, entry, mark, MatchNumber, story.Linked(repeated)), story));
                    }
                }
                else if (words.All(word => Contains(entry.Title, word) || Contains(entry.Rest, word)))
                {
                    titles.Add((ToItem(project, entry, mark, MatchTitle, story.Linked(repeated)), story));
                }
                else if (StoryMatches(story, words))
                {
                    stories.Add((ToItem(project, entry, mark, MatchStory, story.Linked(repeated)), story));
                }
            }
        }

        // The category is read only for the items that are returned (the story is kept from an earlier read).
        List<(SearchItem Item, StoryText Story)> all = [.. numbers, .. titles, .. stories, .. filtered];
        return new SearchResponse(
            all.Take(MaxItems).Select(found => found.Item with { Category = found.Story.Category }).ToList(), all.Count, projects.Select(project => project.Name).ToList(), unreadable);
    }

    // Only a numbered line with a story link is read, and only through StoryReader (fenced to backlog/, no-follow,
    // 1 MiB cap); a refused story matches nothing.
    private static bool StoryMatches(StoryText story, string[] words)
    {
        string? text = story.Text;
        return text is not null && words.All(word => Contains(text, word));
    }

    private static bool Contains(string text, string word)
    {
        return text.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The numbers that are on more than one line of a GitHub backlog: <c>/api/story</c> answers 404 for
    /// them, so they never link a story.</summary>
    private static HashSet<int> Repeated(Backlog backlog)
    {
        return backlog.All
            .Where(entry => entry.Number is not null)
            .GroupBy(entry => entry.Number!.Value)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();
    }

    private static SearchItem ToItem(
        ProjectFolder project, BacklogEntry entry, string mark, string match, bool story)
    {
        return new SearchItem(
            project.Name,
            entry.Number,
            mark,
            entry.Title,
            entry.Rest,
            story,
            match,
            null);
    }

    private static string? Optional(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out StringValues values))
        {
            return null;
        }

        string value = values[0] ?? "";
        return value.Length == 0 ? null : value;
    }

    /// <summary><c>#N</c> or <c>Name#N</c> (spaces allowed around <c>#</c>), or <c>null</c> for a word
    /// search.</summary>
    private static NumberQuery? ParseNumber(string text)
    {
        Match match = NumberPattern().Match(text);
        if (!match.Success || !BacklogParser.TryParseNumber(match.Groups["number"].Value, out int number))
        {
            return null;
        }

        string name = match.Groups["name"].Value;
        return new NumberQuery(name.Length == 0 ? null : name, number);
    }

    private sealed record NumberQuery(string? Project, int Number);

    /// <summary>One item's story, read on first use only (a numbered line with a story link, through
    /// <see cref="StoryReader.Read"/>; for a GitHub item its text in the watcher's memory), then kept for the rest
    /// of the item's checks.</summary>
    private sealed class StoryText
    {
        private readonly ProjectFolder project;

        private readonly BacklogEntry entry;

        private bool read;

        private string? text;

        private readonly GithubStories? github;

        public StoryText(ProjectFolder project, BacklogEntry entry, GithubStories? github)
        {
            this.project = project;
            this.entry = entry;
            this.github = github;
        }

        public string? Text
        {
            get
            {
                if (!read)
                {
                    read = true;
                    text = entry.Number is not int number ? null
                        : github is not null ? github.Story(number)
                        : entry.Story is null ? null
                        : StoryReader.Read(project, entry);
                }

                return text;
            }
        }

        /// <summary>The story's category; for a GitHub item the category of its JSON, else its story text's.</summary>
        public string? Category => github is not null && entry.Category is not null
            ? entry.Category
            : StoryCategory.Parse(Text);

        /// <summary>Whether the item links its story: a file line with a numbered story link, or a GitHub item whose
        /// number is not in <paramref name="repeated"/> and has a story text in memory.</summary>
        public bool Linked(HashSet<int> repeated)
        {
            if (entry.Number is not int number)
            {
                return false;
            }

            return github is null ? entry.Story is not null : !repeated.Contains(number) && Text is not null;
        }
    }

    [GeneratedRegex(@"\A[ \t]*(?<name>[^\s#]*)[ \t]*#[ \t]*(?<number>[0-9]{1,9})[ \t]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();
}
