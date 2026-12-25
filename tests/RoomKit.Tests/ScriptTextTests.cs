using System.IO.Compression;

namespace RoomKit.Tests;

/// <summary>Checks the user-facing texts of the packaged Windows scripts as text, so it runs on every OS.</summary>
public sealed class ScriptTextTests
{
    private const string Net = " Check the network and try again.";
    private const string Admin = " Ask the person who runs the room for help.";
    private const string Wait = " Wait a few minutes and try again.";

    private const string AppBlock = """
        # roomkit:app-begin
        $DataFolder = 'RoomKit'
        $TaskPrefix = 'RoomKit'
        $ServerName = 'roomkit.exe'
        $ZipPrefix = 'roomkit'
        $AppPort = 8000
        $Repository = 'example/roomkit'
        $JobsFolder = 'work/jobs'
        $JobFile = 'job.json'
        # roomkit:app-end
        """;

    private static readonly (string First, string Step)[] Messages =
    [
        ("Invalid response.", Net),
        ("Expected a release list.", Wait),
        ("Invalid release page size.", Admin),
        ("Release list exceeds the scan limit.", Admin),
        ("Unexpected release URL.", Admin),
        ("Invalid release redirect.", Admin),
        ("Download failed.", Net),
        ("Download exceeds limit.", Admin),
        ("Too many release redirects.", Admin),
        ("Content exceeds limit.", Admin),
        ("Release exceeds download limit.", Admin),
        ("ZIP digest refused.", Admin),
        ("Invalid release tag.", Admin),
        ("Release verification failed.", Admin),
    ];

    private static readonly string[] Forbidden = ["http", "token", "roomkit", "controlroom"];

    [Fact]
    public void RepoAndPackedScripts_HaveTheNewTexts()
    {
        using RepoCopy copy = new();
        string repoScripts = Path.Combine(copy.Path, "src", "RoomKit", "scripts");
        CheckScripts(repoScripts);

        copy.Dotnet("pack", "src/RoomKit", "-c", "Release", "-p:Version=1.2.3", "-o", copy.Output);
        using ZipArchive zip = ZipFile.OpenRead(Path.Combine(copy.Output, "RoomKit.1.2.3.nupkg"));
        string packed = Path.Combine(copy.Path, "packed-scripts");
        Directory.CreateDirectory(packed);
        foreach (string name in new[] { "launch-agent.ps1", "updater.ps1" })
        {
            zip.GetEntry("scripts/" + name)!.ExtractToFile(Path.Combine(packed, name));
        }

        CheckScripts(packed);
    }

    [Fact]
    public void Fixture_ExpectsTheStatusSentences()
    {
        string fixture = File.ReadAllText(Path.Combine(RepoCopy.RepoFolder(), "tests", "RoomKit.Tests", "Shared", "WindowsReleaseFixture.ps1"));
        Assert.Contains("'Installed and running.'", fixture, StringComparison.Ordinal);
        Assert.Contains("'Not installed.'", fixture, StringComparison.Ordinal);
        Assert.DoesNotContain("Installed=", fixture, StringComparison.Ordinal);
    }

    private static void CheckScripts(string folder)
    {
        string updater = File.ReadAllText(Path.Combine(folder, "updater.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal);
        string launch = File.ReadAllText(Path.Combine(folder, "launch-agent.ps1")).Replace("\r\n", "\n", StringComparison.Ordinal);

        int begin = updater.IndexOf("# roomkit:app-begin", StringComparison.Ordinal);
        int end = updater.IndexOf("# roomkit:app-end", StringComparison.Ordinal) + "# roomkit:app-end".Length;
        Assert.Equal(AppBlock.Replace("\r\n", "\n", StringComparison.Ordinal), updater[begin..end]);
        Assert.DoesNotContain("roomkit:app", launch, StringComparison.Ordinal);

        string outside = updater.Remove(begin, end - begin);
        foreach ((string first, string step) in Messages)
        {
            string text = first + step;
            Assert.Contains("'" + text + "'", outside, StringComparison.Ordinal);
            Assert.DoesNotContain("'" + first + "'", outside, StringComparison.Ordinal);
            foreach (string word in Forbidden)
            {
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.Equal(1, CountOrdinal(outside, Wait.TrimStart()));
        Assert.Contains("'Expected a release list." + Wait + "'", outside, StringComparison.Ordinal);
        Assert.DoesNotContain("run the install again", outside, StringComparison.Ordinal);

        Assert.Contains("return 'Installed and running.'", launch, StringComparison.Ordinal);
        Assert.Contains("return \"Installed but not running. Check the $TaskPrefix tasks in Task Scheduler.\"", launch, StringComparison.Ordinal);
        Assert.Contains("return 'Not installed.'", launch, StringComparison.Ordinal);
        Assert.DoesNotContain("Installed=", launch, StringComparison.Ordinal);
        Assert.DoesNotContain("Installed=", updater, StringComparison.Ordinal);
    }

    private static int CountOrdinal(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
