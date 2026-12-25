using System.Text.Json;
using System.Text.Json.Nodes;

namespace RoomKit.Tests;

/// <summary>AC-1, AC-2, AC-4, AC-5, AC-6: the C# estimate against what the factory's <c>job.py estimate</c> printed for
/// the same files (<c>EstimateCases/README.md</c>). Each case's <c>root/</c> and <c>records/</c> are copied to their own
/// temp folders, and every item's project, number, category and estimate must equal the expected JSON, in order.</summary>
public sealed class EstimateParityTests
{
    /// <summary>The cases the spec asks for.</summary>
    public static readonly string[] Required = ["history", "few", "empty"];

    public static string CasesFolder => Path.Combine(AppContext.BaseDirectory, "EstimateCases");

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
        Assert.Equal(Required.Order(StringComparer.Ordinal), Names());
        Assert.True(File.Exists(Path.Combine(CasesFolder, "README.md")));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Case_MatchesJobPy(string name)
    {
        using CaseCopy copy = new(name);
        JsonArray expected = (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(CasesFolder, name, "expected.json")))!;

        AssertSame(expected, copy.Rows());
    }

    [Fact]
    public void History_CoversEveryGroup()
    {
        using CaseCopy copy = new("history");
        JsonArray rows = copy.Rows();
        string[] groups = [.. rows.Select(row => (string)row!["estimate"]!["group"]!).Distinct().Order(StringComparer.Ordinal)];

        Assert.Equal(["all", "category", "project+category"], groups);
        Assert.Contains(rows, row => row!["estimate"]!["tokens"] is null && (string)row["estimate"]!["group"]! != "all");
        Assert.Contains(rows, row => row!["category"] is null);
        Assert.Contains(rows, row => (string?)row!["category"] == "Feature");
    }

    [Fact]
    public void Empty_IsGroupNone()
    {
        using CaseCopy copy = new("empty");
        JsonNode estimate = copy.Rows().Single()!["estimate"]!;

        Assert.Equal("none", (string)estimate["group"]!);
        Assert.Equal(0, (int)estimate["jobs"]!);
        Assert.Null(estimate["runtime"]);
        Assert.Null(estimate["tokens"]);
    }

    /// <summary>Fails with both JSON texts when the rows differ; titles are left out of the comparison.</summary>
    internal static void AssertSame(JsonArray expected, JsonArray actual)
    {
        foreach (JsonNode? row in expected)
        {
            ((JsonObject)row!).Remove("title");
        }

        Assert.True(
            JsonNode.DeepEquals(expected, actual),
            "expected:\n" + expected.ToJsonString() + "\nactual:\n" + actual.ToJsonString());
    }

    /// <summary>The C# rows as job.py prints them, without titles: {project, item, category, estimate}.</summary>
    internal static JsonArray Rows(string root, string records, string develop)
    {
        EstimateReader reader = new(root, "factory/jobs", "state.json", records, develop, GithubBacklogs.None);
        JsonArray rows = [];
        foreach (EstimateRow row in reader.Estimates(reader.History()))
        {
            rows.Add(new JsonObject
            {
                ["project"] = row.Project,
                ["item"] = row.Item,
                ["category"] = row.Category,
                ["estimate"] = JsonSerializer.SerializeToNode(row.Estimate, JsonSerializerOptions.Web),
            });
        }

        return rows;
    }

    /// <summary>A case's <c>root/</c> and <c>records/</c> in temp folders of their own (deleted on dispose); the
    /// develop folder is missing.</summary>
    internal sealed class CaseCopy : IDisposable
    {
        private readonly TempFactoryRoot root = new();

        private readonly TempFactoryRoot records = new();

        public CaseCopy(string name)
        {
            string folder = Path.Combine(CasesFolder, name);
            RepoCopy.CopyFolder(Path.Combine(folder, "root"), root.Path);
            if (Directory.Exists(Path.Combine(folder, "records")))
            {
                RepoCopy.CopyFolder(Path.Combine(folder, "records"), records.Path);
            }
        }

        public string Root => root.Path;

        public string Records => records.Path;

        public string Develop => Path.Combine(records.Path, "no-develop");

        public JsonArray Rows()
        {
            return EstimateParityTests.Rows(Root, Records, Develop);
        }

        public void Dispose()
        {
            root.Dispose();
            records.Dispose();
        }
    }
}
